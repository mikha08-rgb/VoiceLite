import { NextRequest, NextResponse } from 'next/server';
import { randomUUID } from 'node:crypto';
import { z } from 'zod';
import { ipAddress } from '@vercel/edge';
import { prisma } from '@/lib/prisma';
import { checkRateLimit, emailResendRateLimit, fallbackEmailResendLimit } from '@/lib/ratelimit';
import { sendLicenseEmail } from '@/lib/emails/license-email';
import { recordLicenseEvent, usableLicensesOf } from '@/lib/licensing';
import { describeError, logger } from '@/lib/logger';
import { normalizeEmail } from '@/lib/email-address';

const bodySchema = z.object({
  // Must accept every address the webhook can store, or that buyer can't recover a key.
  email: z.string().transform(normalizeEmail).pipe(z.string()),
});

// Room for the email retries, as in the Stripe webhook.
export const maxDuration = 60;

const MAX_LICENSES_PER_REQUEST = 5;

// The IP limit alone does not stop somebody with many addresses from flooding a known
// customer and using up the Resend quota that new buyers' key emails need.
const MAX_RESENDS_PER_DAY = 3;
const RESEND_CLAIM_MS = maxDuration * 1000;

/** Emails one license, unless it was already resent too often or is being sent right now. */
async function resendLicense(
  license: { id: string; licenseKey: string; email: string; lastEmailSentAt: Date | null },
  requestId: string,
  ip: string,
) {
  // Only one of several simultaneous requests can claim the license, so they cannot all
  // read the same count below.
  const claim = await prisma.license.updateMany({
    where: {
      id: license.id,
      OR: [
        { lastEmailSentAt: null },
        { lastEmailSentAt: { lt: new Date(Date.now() - RESEND_CLAIM_MS) } },
      ],
    },
    data: { lastEmailSentAt: new Date() },
  });
  const resends = claim.count === 1
    ? await prisma.licenseEvent.count({
        where: {
          licenseId: license.id,
          type: 'email_resent',
          createdAt: { gte: new Date(Date.now() - 24 * 60 * 60 * 1000) },
        },
      })
    : null;
  if (resends === null || resends >= MAX_RESENDS_PER_DAY) {
    logger.warn('License resend skipped: sent too recently or too often', { requestId, licenseId: license.id, resends });
    return;
  }

  const emailResult = await sendLicenseEmail({
    email: license.email,
    licenseKey: license.licenseKey,
    licenseId: license.id,
    requestId,
  });

  if (emailResult.success) {
    logger.info('License retrieval email sent', {
      requestId,
      licenseId: license.id,
      messageId: emailResult.messageId,
    });
    await recordLicenseEvent(license.id, 'email_resent', {
      email: license.email,
      messageId: emailResult.messageId,
      source: 'self_service_retrieval',
      ip,
    });
  } else {
    logger.error('Failed to send license retrieval email', emailResult.error, {
      requestId,
      licenseId: license.id,
    });
    await recordLicenseEvent(license.id, 'email_failed', {
      email: license.email,
      error: describeError(emailResult.error),
      source: 'self_service_retrieval',
      ip,
    });
    // Nothing was sent, so let the customer try again at once.
    await prisma.license.update({
      where: { id: license.id },
      data: { lastEmailSentAt: license.lastEmailSentAt },
    });
  }
}

/**
 * Self-service license retrieval endpoint.
 * Customers can request their license key be resent to their email.
 * Rate limited per IP and per license to prevent enumeration and spam.
 */
export async function POST(request: NextRequest) {
  const requestId = request.headers.get('x-request-id') ?? randomUUID();

  try {
    const body = await request.json();
    const { email } = bodySchema.parse(body);
    const normalizedEmail = email.toLowerCase();

    // Rate limit by IP (3 requests/hour). Passing the fallback limiter makes a
    // Redis outage degrade to in-memory limiting instead of failing closed
    // (checkRateLimit with no fallback blocks ALL requests on Redis failure).
    const ip = ipAddress(request) || 'unknown';
    const rateLimit = await checkRateLimit(ip, emailResendRateLimit, fallbackEmailResendLimit);
    if (!rateLimit.allowed) {
      return NextResponse.json(
        { error: 'Too many requests. Please try again later.' },
        { status: 429 }
      );
    }

    // Every license that still works: a canceled or expired key would only fail to
    // activate. Least recently emailed first, so that an address with more than
    // MAX_LICENSES_PER_REQUEST gets the rest by asking again.
    const licenses = await prisma.license.findMany({
      where: usableLicensesOf(normalizedEmail),
      orderBy: [{ lastEmailSentAt: { sort: 'asc', nulls: 'first' } }, { createdAt: 'desc' }],
      take: MAX_LICENSES_PER_REQUEST,
      select: { id: true, licenseKey: true, email: true, lastEmailSentAt: true },
    });

    // Known limit: sending takes longer than this delay hides, so the response time still
    // hints at whether the address is a customer. after() would hide it, but Next.js
    // documents it as best-effort and unsuitable for sending emails, and a buyer getting
    // the key matters more.
    await new Promise(resolve => setTimeout(resolve, 50 + Math.random() * 100));

    // Always return same response to prevent email enumeration
    const successMessage = 'If a license exists for this email, you will receive it shortly. Please check your spam folder.';

    if (licenses.length === 0) {
      logger.info('License retrieval found no usable license', { requestId });
    }

    // One email per license. Let every one finish before reporting a database failure.
    const results = await Promise.allSettled(licenses.map(license => resendLicense(license, requestId, ip)));
    const failed = results.find(result => result.status === 'rejected');
    if (failed) throw failed.reason;

    return NextResponse.json({ success: true, message: successMessage });
  } catch (error) {
    if (error instanceof z.ZodError) {
      return NextResponse.json({ error: 'Invalid email address' }, { status: 400 });
    }

    logger.error('License retrieval failed', error, { requestId });
    return NextResponse.json({ error: 'Unable to process request' }, { status: 500 });
  }
}
