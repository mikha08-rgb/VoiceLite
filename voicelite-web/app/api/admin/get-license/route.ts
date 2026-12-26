import { NextRequest, NextResponse } from 'next/server';
import { prisma } from '@/lib/prisma';
import { sendLicenseEmail } from '@/lib/emails/license-email';
import { isAdminAuthenticated } from '@/lib/admin-auth';
import { describeError, logger } from '@/lib/logger';
import { normalizeEmail } from '@/lib/email-address';
import { recordLicenseEvent, usableLicensesOf } from '@/lib/licensing';

// Temporary admin endpoint to get license by email
export async function POST(request: NextRequest) {
  // Authenticate admin request
  if (!isAdminAuthenticated(request)) {
    return NextResponse.json({ error: 'Unauthorized' }, { status: 401 });
  }

  try {
    const { email: rawEmail, sendEmail } = await request.json();
    const email = normalizeEmail(rawEmail);

    if (!email) {
      return NextResponse.json({ error: 'Valid email required' }, { status: 400 });
    }

    // Find the license. Storage lowercases emails (upsertLicenseFromStripe), so
    // the lookup must too - a case-mismatched query returned false 404s, which
    // led operators to mint duplicate licenses.
    // Prefer a license that works; fall back to a canceled or expired one so the
    // operator still sees that it exists.
    const license = await prisma.license.findFirst({
      where: usableLicensesOf(email),
      orderBy: { createdAt: 'desc' },
    }) ?? await prisma.license.findFirst({
      where: { email: email.toLowerCase() },
      orderBy: { createdAt: 'desc' },
    });

    if (!license) {
      return NextResponse.json({ error: 'License not found' }, { status: 404 });
    }

    let emailResult = null;
    if (sendEmail) {
      emailResult = await sendLicenseEmail({
        email: license.email,
        licenseKey: license.licenseKey,
      });
      if (emailResult.success) {
        // Lets the sales check see that the buyer got the key after all.
        try {
          await recordLicenseEvent(license.id, 'email_sent', {
            messageId: emailResult.messageId,
            email: license.email,
            manual: true,
          });
        } catch (error) {
          logger.error('License email was sent but could not be recorded', error, { licenseId: license.id });
        }
      }
    }

    return NextResponse.json({
      success: true,
      license: {
        id: license.id,
        email: license.email,
        licenseKey: license.licenseKey,
        type: license.type,
        status: license.status,
        createdAt: license.createdAt,
      },
      emailSent: emailResult?.success || false,
      emailMessageId: emailResult?.messageId,
    });
  } catch (error) {
    console.error('Error getting license:', describeError(error));
    // Mirror process-payment's sanitization: never leak raw error internals
    // (Prisma constraint details etc.) outside development.
    const sanitizedError = process.env.NODE_ENV === 'development'
      ? (error instanceof Error ? error.message : String(error))
      : 'License lookup failed. Please try again or contact support.';
    return NextResponse.json(
      { error: sanitizedError },
      { status: 500 }
    );
  }
}
