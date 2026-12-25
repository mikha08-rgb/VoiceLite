/**
 * Fix Missing Stripe Webhooks
 *
 * This script:
 * 1. Fetches every completed checkout from Stripe and skips fully refunded ones
 * 2. Creates missing License records in the database
 * 3. Sends license emails to customers who never received them
 *
 * A purchase counts as handled when a license exists for its payment, whatever that
 * license's status is, so refunded and hand-issued licenses are left alone.
 * Purchases it cannot judge safely are only listed for a manual check.
 *
 * Use this when Stripe webhooks failed to process purchases.
 */

import Stripe from 'stripe';
import { prisma } from '../lib/prisma';
import { sendLicenseEmail } from '../lib/emails/license-email';
import { upsertLicenseFromStripe, recordLicenseEvent } from '../lib/licensing';
import { normalizeEmail } from '../lib/email-address';
import { describeError } from '../lib/logger';
import { LicenseType } from '@prisma/client';

function getStripeClient() {
  if (!process.env.STRIPE_SECRET_KEY || process.env.STRIPE_SECRET_KEY === 'sk_test_placeholder') {
    throw new Error('STRIPE_SECRET_KEY must be configured');
  }
  return new Stripe(process.env.STRIPE_SECRET_KEY, {
    apiVersion: '2025-09-30.clover',
  });
}

export async function fixMissingWebhooks(dryRun: boolean = true) {
  console.log('🔍 Checking Stripe for Missing Purchases\n');
  console.log('='.repeat(70));

  if (dryRun) {
    console.log('\n⚠️  DRY RUN MODE - No changes will be made');
    console.log('   Set DRY_RUN=false to actually create licenses and send emails\n');
  }

  const stripe = getStripeClient();

  try {
    console.log('\n📊 Step 1: Comparing Completed Stripe Checkouts With the Database...');

    const missingPurchases: Array<{
      session: Stripe.Checkout.Session;
      email: string;
      customerId: string;
      paymentRef: string;
      otherLicenses: number;
    }> = [];
    const manualChecks: string[] = [];
    let checked = 0;
    let refunded = 0;

    // for await fetches every page, not only the first 100 sessions.
    for await (const session of stripe.checkout.sessions.list({
      limit: 100,
      status: 'complete',
      expand: ['data.payment_intent.latest_charge'],
    })) {
      checked++;
      const payment = session.payment_intent as Stripe.PaymentIntent | null;
      const charge = payment?.latest_charge as Stripe.Charge | null | undefined;
      const subscriptionId = typeof session.subscription === 'string' ? session.subscription : session.subscription?.id;

      // The webhook stores the payment ID, or the session ID for a 100% promo code.
      // An admin may have entered any of these by hand.
      const references = [payment?.id, session.id, charge?.id].filter(id => id !== undefined);
      const existingLicense = await prisma.license.findFirst({
        where: {
          OR: [
            { stripePaymentIntentId: { in: references } },
            ...(subscriptionId ? [{ stripeSubscriptionId: subscriptionId }] : []),
          ],
        },
      });
      if (existingLicense) continue;

      if (charge?.refunded) { // true only for a full refund
        refunded++;
        continue;
      }

      const email = normalizeEmail(session.customer_email || session.customer_details?.email);
      const customerId = typeof session.customer === 'string' ? session.customer : session.customer?.id;

      let problem: string | null = null;
      if (session.mode !== 'payment') problem = `${session.mode} checkout, no longer sold`;
      else if (session.payment_status === 'unpaid') problem = 'not paid yet';
      else if (!email || !customerId) problem = 'missing usable email or customer ID';
      else if (charge?.disputed) problem = 'payment is disputed';
      else if (!charge && session.amount_total !== 0) problem = 'no charge found, cannot rule out a refund';
      if (problem || !email || !customerId) {
        manualChecks.push(`${session.id}: ${problem}`);
        continue;
      }

      missingPurchases.push({
        session,
        email,
        customerId,
        paymentRef: payment?.id ?? session.id,
        otherLicenses: await prisma.license.count({ where: { email: email.toLowerCase() } }),
      });
    }

    console.log(`   Checked ${checked} completed checkout(s), skipped ${refunded} fully refunded\n`);
    if (manualChecks.length > 0) {
      console.log(`⚠️  ${manualChecks.length} checkout(s) without a license need a manual check in Stripe:`);
      manualChecks.forEach(line => console.log(`   - ${line}`));
      console.log('');
    }

    console.log(`   Found ${missingPurchases.length} purchase(s) missing from database:\n`);

    if (missingPurchases.length === 0) {
      console.log('✅ No purchase needs a new license.');
      console.log('   The issue might be that emails failed to send (not webhook failure).\n');
      return;
    }

    // Display missing purchases
    missingPurchases.forEach((purchase, i) => {
      console.log(`   ${i + 1}. ${purchase.email}`);
      console.log(`      Customer ID: ${purchase.customerId}`);
      console.log(`      Session ID: ${purchase.session.id}`);
      console.log(`      Payment: ${purchase.paymentRef}`);
      if (purchase.otherLicenses > 0) {
        console.log(`      ⚠️  This address already has ${purchase.otherLicenses} other license(s) - check for a hand-issued replacement`);
      }
      console.log(`      Amount: $${(purchase.session.amount_total || 0) / 100}`);
      console.log(`      Date: ${new Date(purchase.session.created * 1000).toISOString()}`);
      console.log('');
    });

    if (dryRun) {
      console.log('\n='.repeat(70));
      console.log('📝 DRY RUN SUMMARY');
      console.log('='.repeat(70));
      console.log(`\n✅ Found ${missingPurchases.length} customer(s) who need licenses`);
      console.log('\n🚀 To fix this, run:');
      console.log('   DRY_RUN=false npx dotenv-cli -e .env.local -- npx tsx scripts/fix-stripe-webhooks.ts');
      console.log('\nThis will:');
      console.log('   1. Create License records in database');
      console.log('   2. Generate license keys');
      console.log('   3. Send emails with license keys');
      console.log('   4. Record all events in audit trail\n');
      return;
    }

    // Step 3: Create licenses and send emails
    console.log('\n='.repeat(70));
    console.log('🚀 Step 3: Creating Licenses and Sending Emails...');
    console.log('='.repeat(70));

    let successCount = 0;
    let failCount = 0;

    for (const purchase of missingPurchases) {
      console.log(`\nProcessing: ${purchase.email}`);

      try {
        // Create license
        const license = await upsertLicenseFromStripe({
          email: purchase.email,
          type: LicenseType.LIFETIME,
          stripeCustomerId: purchase.customerId,
          stripePaymentIntentId: purchase.paymentRef,
        });

        console.log(`   ✅ License created: ${license.id}`);

        // Send email
        const emailResult = await sendLicenseEmail({
          email: purchase.email,
          licenseKey: license.licenseKey
        });

        if (emailResult.success) {
          console.log(`   ✅ Email sent (Message ID: ${emailResult.messageId})`);
          await recordLicenseEvent(license.id, 'email_sent', {
            messageId: emailResult.messageId,
            email: purchase.email,
            reason: 'retroactive_webhook_fix'
          });
          successCount++;
        } else {
          console.log(`   ❌ Email failed: ${describeError(emailResult.error)}`);
          await recordLicenseEvent(license.id, 'email_failed', {
            error: describeError(emailResult.error),
            email: purchase.email,
            reason: 'retroactive_webhook_fix'
          });
          failCount++;
        }

        // Rate limiting
        await new Promise(resolve => setTimeout(resolve, 200));

      } catch (error) {
        console.log(`   ❌ Error: ${error}`);
        failCount++;
      }
    }

    console.log('\n' + '='.repeat(70));
    console.log('📊 FINAL SUMMARY');
    console.log('='.repeat(70));
    console.log(`\n✅ Successful: ${successCount}`);
    console.log(`❌ Failed: ${failCount}`);
    console.log(`📧 Total processed: ${missingPurchases.length}`);
    console.log(`\n💡 Next steps:`);
    console.log(`   1. Verify webhook endpoint is configured in Stripe`);
    console.log(`   2. Check https://dashboard.stripe.com/webhooks`);
    console.log(`   3. Ensure endpoint is: https://voicelite.app/api/webhook`);
    console.log(`   4. Deploy the email format fix to production\n`);

  } catch (error) {
    console.error('\n❌ Error:', error);
    throw error;
  } finally {
    await prisma.$disconnect();
  }
}

async function main() {
  const dryRun = process.env.DRY_RUN !== 'false';

  try {
    await fixMissingWebhooks(dryRun);
  } catch (error) {
    console.error('\n💥 Script failed:', error);
    process.exit(1);
  }
}

// Not when a test imports this file.
if (require.main === module) main();
