import { Resend } from 'resend';
import { randomUUID } from 'node:crypto';
import { logger } from '@/lib/logger';
import { CURRENT_VERSION } from '@/lib/version';

// Singleton Resend client - lazy initialized for serverless compatibility
let resendClient: Resend | null = null;

export function getResendClient(): Resend {
  // Return cached client if already initialized
  if (resendClient) {
    return resendClient;
  }

  const key = process.env.RESEND_API_KEY;
  if (!key || key === 're_placeholder') {
    // Log detailed error for debugging in production
    logger.error('RESEND_API_KEY missing or placeholder; email sending will fail');
    throw new Error('RESEND_API_KEY must be configured for email sending');
  }

  // Create and cache client
  resendClient = new Resend(key);
  logger.debug('Resend client initialized');
  return resendClient;
}

export interface LicenseEmailData {
  email: string;
  licenseKey: string;
  licenseId?: string;
  requestId?: string;
  /** Only for a new purchase, not when a key is sent again. */
  receipt?: Receipt;
}

export interface Receipt {
  order: string;
  date: string;
  total?: string;
  url?: string;
}

export interface LicenseEmailResult {
  success: boolean;
  messageId?: string;
  error?: unknown;
  attempts?: number;
}

/**
 * Retry configuration for email sending
 * Uses exponential backoff: 1s, 2s, 4s delays between attempts
 */
const RETRY_CONFIG = {
  maxAttempts: 3,
  baseDelayMs: 1000,
  maxDelayMs: 10000,
};

/**
 * Delay helper with exponential backoff
 */
async function delay(attempt: number): Promise<void> {
  const delayMs = Math.min(
    RETRY_CONFIG.baseDelayMs * Math.pow(2, attempt),
    RETRY_CONFIG.maxDelayMs
  );
  return new Promise(resolve => setTimeout(resolve, delayMs));
}

export async function sendLicenseEmail({
  email,
  licenseKey,
  licenseId,
  requestId,
  receipt,
}: LicenseEmailData): Promise<LicenseEmailResult> {
  const correlation = licenseId
    ? { licenseId, requestId }
    : { requestId: requestId ?? randomUUID() };

  // CONFIG FIX: there used to be a fallback to 'VoiceLite <basementhustlellc@gmail.com>'
  // here, but a gmail address can never be a Resend-verified sender, so every send
  // through the fallback silently failed. Missing/empty RESEND_FROM_EMAIL is a config
  // error like a missing RESEND_API_KEY: fail fast before the retry loop (retrying
  // cannot fix configuration). We return { success: false } rather than throwing so
  // the caller contract holds - the webhook checks emailResult.success and throws
  // RetriableError, which keeps Stripe retrying until the env var is fixed.
  const fromEmail = process.env.RESEND_FROM_EMAIL;
  if (!fromEmail || fromEmail.trim() === '') {
    const configError = new Error('RESEND_FROM_EMAIL must be configured with a Resend-verified sender for email sending');
    logger.error('License email sender is not configured', configError, correlation);
    return { success: false, error: configError, attempts: 0 };
  }

  const downloadUrl = `https://voicelite.app/api/download?version=${CURRENT_VERSION}`;

  const receiptLines = receipt
    ? ['VoiceLite Pro, one-time purchase', ...(receipt.total ? [`Total paid: ${receipt.total}`] : []), `Date: ${receipt.date}`, `Order: ${receipt.order}`]
    : [];
  const receiptHtml = receipt ? `
    <div style="background: white; border: 1px solid #e5e7eb; padding: 20px; margin: 25px 0; border-radius: 8px;">
      <h3 style="margin-top: 0; color: #1f2937; font-size: 18px;">Your receipt</h3>
      ${receiptLines.map(line => `<p style="color: #4b5563; font-size: 14px; margin: 4px 0; word-break: break-all;">${line}</p>`).join('\n      ')}
      ${receipt.url ? `<p style="font-size: 14px; margin: 10px 0 0 0;"><a href="${receipt.url}" style="color: #2563eb;">View or print the full receipt</a></p>` : ''}
    </div>
` : '';
  const receiptText = receipt
    ? `\nYour receipt\n${receiptLines.join('\n')}\n${receipt.url ? `View or print the full receipt: ${receipt.url}\n` : ''}`
    : '';

  const html = `
<!DOCTYPE html>
<html>
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
</head>
<body style="font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; max-width: 600px; margin: 0 auto; padding: 20px;">
  <div style="background: linear-gradient(135deg, #2563eb 0%, #4f46e5 100%); padding: 30px; border-radius: 10px 10px 0 0; text-align: center;">
    <h1 style="color: white; margin: 0; font-size: 28px;">🎤 VoiceLite Pro</h1>
  </div>

  <div style="background: #f9fafb; padding: 30px; border-radius: 0 0 10px 10px;">
    <h2 style="color: #1f2937; margin-top: 0;">Thank you for your purchase! 🎉</h2>

    <p style="color: #4b5563; font-size: 16px;">
      Your VoiceLite Pro license is ready. Here's your license key:
    </p>

    <div style="background: white; border: 2px solid #2563eb; border-radius: 8px; padding: 20px; margin: 25px 0; text-align: center;">
      <p style="margin: 0 0 10px 0; color: #6b7280; font-size: 14px; font-weight: 600; text-transform: uppercase; letter-spacing: 1px;">Your License Key</p>
      <p style="margin: 0; font-size: 20px; font-weight: bold; color: #2563eb; font-family: 'Courier New', monospace; word-break: break-all;">
        ${licenseKey}
      </p>
    </div>

    <div style="background: white; border-left: 4px solid #2563eb; padding: 20px; margin: 25px 0; border-radius: 4px;">
      <h3 style="margin-top: 0; color: #1f2937; font-size: 18px;">📝 How to Activate:</h3>
      <ol style="color: #4b5563; padding-left: 20px; margin: 10px 0;">
        <li style="margin: 8px 0;">Open VoiceLite. If you don't have it yet, download it below.</li>
        <li style="margin: 8px 0;">Go to <strong>Settings → Account</strong></li>
        <li style="margin: 8px 0;">Paste your license key and click <strong>Activate</strong></li>
        <li style="margin: 8px 0;">Your word list is in Settings, under Dictionary. For translation, go to Settings, then Transcription, turn on Translate my speech to English, pick your language, click Install translation model (about 154 MB), then click Save.</li>
      </ol>
    </div>

    <div style="background: #f0f9ff; border: 1px solid #bae6fd; padding: 20px; margin: 25px 0; border-radius: 8px;">
      <h3 style="margin-top: 0; color: #1f2937; font-size: 18px;">✨ What's Included:</h3>
      <ul style="color: #4b5563; padding-left: 20px; margin: 10px 0; list-style: none;">
        <li style="margin: 8px 0;">✓ <strong>Custom dictionary</strong>: names and unusual words, written your way</li>
        <li style="margin: 8px 0;">✓ <strong>Translate to English</strong>: speak Spanish, French or German and get English text</li>
        <li style="margin: 8px 0;">✓ Use it on <strong>up to 3 PCs</strong></li>
        <li style="margin: 8px 0;">✓ <strong>Priority email support</strong></li>
        <li style="margin: 8px 0;">✓ Supports continued VoiceLite development</li>
      </ul>
    </div>

    <div style="text-align: center; margin: 30px 0;">
      <a href="${downloadUrl}"
         style="display: inline-block; background: #2563eb; color: white; padding: 14px 32px; text-decoration: none; border-radius: 8px; font-weight: 600; font-size: 16px;">
        Download VoiceLite for Windows
      </a>
    </div>
${receiptHtml}
    <hr style="border: none; border-top: 1px solid #e5e7eb; margin: 30px 0;">

    <p style="color: #6b7280; font-size: 14px; margin: 10px 0;">
      <strong>Need help?</strong> Just reply to this email and we'll assist you.
    </p>

    <p style="color: #6b7280; font-size: 14px; margin: 10px 0;">
      Thank you for supporting VoiceLite!
    </p>

    <p style="color: #6b7280; font-size: 14px; margin: 10px 0;">
      – The VoiceLite Team
    </p>
  </div>

  <div style="text-align: center; margin-top: 20px; padding: 20px; color: #9ca3af; font-size: 12px;">
    <p style="margin: 5px 0;">© ${new Date().getFullYear()} VoiceLite. All rights reserved.</p>
    <p style="margin: 5px 0;">
      <a href="https://voicelite.app" style="color: #2563eb; text-decoration: none;">voicelite.app</a>
    </p>
  </div>
</body>
</html>
  `.trim();

  const text = `
VoiceLite Pro - Thank You for Your Purchase!

Your License Key: ${licenseKey}

How to Activate:
1. Open VoiceLite. If you don't have it yet, download it below.
2. Go to Settings → Account
3. Paste your license key and click Activate
4. Your word list is in Settings, under Dictionary. For translation, go to Settings, then Transcription, turn on Translate my speech to English, pick your language, click Install translation model (about 154 MB), then click Save.

What's Included:
✓ Custom dictionary: names and unusual words, written your way
✓ Translate to English: speak Spanish, French or German and get English text
✓ Use it on up to 3 PCs
✓ Priority email support
✓ Supports continued VoiceLite development


Download VoiceLite for Windows:
${downloadUrl}
${receiptText}
Need help? Just reply to this email.

– The VoiceLite Team
`.trim();

  // HIGH-1 FIX: Retry with exponential backoff (3 attempts)
  // Previously relied on Stripe webhook retries which is unreliable
  let lastError: unknown;

  for (let attempt = 0; attempt < RETRY_CONFIG.maxAttempts; attempt++) {
    try {
      if (attempt > 0) {
        logger.info('Retrying license email delivery', {
          ...correlation,
          attempt: attempt + 1,
          maxAttempts: RETRY_CONFIG.maxAttempts,
        });
        await delay(attempt); // Exponential backoff before retry
      } else {
        logger.info('Sending license email', correlation);
      }

      const resend = getResendClient();
      const result = await resend.emails.send({
        from: fromEmail,
        to: email,
        replyTo: 'basementhustlellc@gmail.com',
        subject: 'Your VoiceLite Pro License Key',
        html,
        text,
      });

      // CRITICAL FIX: the Resend SDK NEVER throws - every failure (validation,
      // rate limit, even network errors) comes back as { data: null, error }.
      // Not checking result.error meant every failure was reported as
      // { success: true, messageId: undefined } and the retry loop was dead code.
      if (result.error) {
        lastError = result.error;
        logger.error('Resend API rejected license email', result.error, {
          ...correlation,
          attempt: attempt + 1,
          maxAttempts: RETRY_CONFIG.maxAttempts,
        });
        continue; // Next attempt - exponential backoff applies at the top of the loop
      }

      logger.info('Resend API accepted license email', {
        ...correlation,
        messageId: result.data?.id,
        attempt: attempt + 1,
      });

      return { success: true, messageId: result.data?.id, attempts: attempt + 1 };
    } catch (error) {
      lastError = error;
      logger.error('License email attempt failed', error, {
        ...correlation,
        attempt: attempt + 1,
        maxAttempts: RETRY_CONFIG.maxAttempts,
      });

      // Don't retry on configuration errors (API key / from-address issues)
      if (error instanceof Error && (error.message.includes('RESEND_API_KEY') || error.message.includes('RESEND_FROM_EMAIL'))) {
        logger.error('License email configuration error; not retrying', error, correlation);
        break;
      }
    }
  }

  // All retries exhausted
  logger.error('Failed to send license email after all retries', lastError, {
    ...correlation,
    attempts: RETRY_CONFIG.maxAttempts,
  });
  return { success: false, error: lastError, attempts: RETRY_CONFIG.maxAttempts };
}
