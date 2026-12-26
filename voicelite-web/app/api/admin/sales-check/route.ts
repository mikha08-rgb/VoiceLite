import { NextRequest, NextResponse } from 'next/server';
import Stripe from 'stripe';
import { prisma } from '@/lib/prisma';
import { isAdminAuthenticated } from '@/lib/admin-auth';
import { getResendClient } from '@/lib/emails/license-email';
import { describeError, logger } from '@/lib/logger';

export const dynamic = 'force-dynamic';
export const maxDuration = 60;

const DAY_SECONDS = 24 * 60 * 60;
// How long a sale is watched. It also ends the daily alert for a sale the owner settled by hand.
const LOOK_BACK_SECONDS = 7 * DAY_SECONDS;
// Stripe retries a failed webhook within minutes; do not raise an alarm while it does.
const GRACE_SECONDS = 60 * 60;
// Keeps this check from using up the Resend rate limit that a buyer's key email needs.
const RESEND_PAUSE_MS = 500;

const SENT_EVENTS = ['email_sent', 'email_resent', 'email_resent_manual'];
const UNDELIVERED = ['bounced', 'failed', 'suppressed', 'canceled'];

type Problem = { session: string; reason: string };

/**
 * Read-only: finds recent buyers who paid and have no key. .github/workflows/sales-check.yml
 * asks daily, and GitHub emails the owner when the answer is not 200, so the alert does not
 * depend on Resend, the database or this site working.
 *
 * 200 nothing wrong, 409 at least one buyer has no key, 503 could not find out.
 * The answer names Stripe sessions only, never a buyer or a key.
 */
export async function GET(request: NextRequest) {
  // Its own token, so that GitHub does not hold the one that can create licenses.
  // Without it the check is off; undefined would fall back to the admin token.
  if (!isAdminAuthenticated(request, process.env.SALES_CHECK_TOKEN ?? '')) {
    return NextResponse.json({ error: 'Unauthorized' }, { status: 401 });
  }

  const problems: Problem[] = [];
  let incomplete = false;
  let bouncesChecked = true;
  try {
    if (!process.env.STRIPE_SECRET_KEY) throw new Error('STRIPE_SECRET_KEY must be configured');
    const stripe = new Stripe(process.env.STRIPE_SECRET_KEY, { apiVersion: '2025-09-30.clover' });
    const now = Math.floor(Date.now() / 1000);

    for await (const session of stripe.checkout.sessions.list({
      limit: 100,
      status: 'complete',
      // A checkout page stays open for up to a day, so the payment can be that much newer.
      created: { gte: now - LOOK_BACK_SECONDS - DAY_SECONDS },
      expand: ['data.payment_intent.latest_charge'],
    })) {
      const payment = session.payment_intent as Stripe.PaymentIntent | null;
      const charge = payment?.latest_charge as Stripe.Charge | null | undefined;
      const paidAt = charge?.created ?? session.created;
      if (session.payment_status === 'unpaid' || charge?.refunded) continue;
      if (paidAt > now - GRACE_SECONDS || paidAt < now - LOOK_BACK_SECONDS) continue;

      const license = await prisma.license.findFirst({
        // The same references as in scripts/fix-stripe-webhooks.ts.
        where: { stripePaymentIntentId: { in: [payment?.id, session.id, charge?.id].filter(id => id !== undefined) } },
        select: {
          status: true,
          events: { where: { type: { in: SENT_EVENTS } }, orderBy: { createdAt: 'desc' }, take: 5 },
        },
      });
      if (!license) {
        problems.push({ session: session.id, reason: 'paid, but no license exists' });
        continue;
      }
      if (license.status !== 'ACTIVE') continue;
      if (license.events.length === 0) {
        problems.push({ session: session.id, reason: 'license exists, but its email was never sent' });
        continue;
      }

      // Resend accepting an email says nothing about it arriving.
      let bounced = 0;
      for (const event of license.events) {
        const messageId = event.metadata ? JSON.parse(event.metadata).messageId : undefined;
        if (!messageId || !bouncesChecked) break;
        await new Promise(resolve => setTimeout(resolve, RESEND_PAUSE_MS));
        const { data, error } = await getResendClient().emails.get(messageId);
        const errorName: string | undefined = error?.name; // the SDK's type misses some names
        if (errorName === 'restricted_api_key') {
          bouncesChecked = false; // a key that may only send; the workflow shows a warning
        } else if (error && errorName !== 'not_found') { // not found: Resend no longer keeps it
          logger.error('Sales check could not ask Resend about an email', error, { sessionId: session.id });
          incomplete = true;
        }
        if (!data || !UNDELIVERED.includes(data.last_event)) break;
        bounced++;
      }
      if (bounced === license.events.length) {
        problems.push({ session: session.id, reason: 'the license email did not arrive' });
      }
    }
  } catch (error) {
    logger.error('Sales check could not finish', error);
    incomplete = true;
  }

  // Also logged, because the workflow must not print this in a public repository.
  for (const problem of problems) logger.error(`Sale needs attention: ${problem.reason}`, undefined, { sessionId: problem.session });
  return NextResponse.json(
    { problems, complete: !incomplete, bouncesChecked },
    { status: problems.length > 0 ? 409 : incomplete ? 503 : 200 },
  );
}
