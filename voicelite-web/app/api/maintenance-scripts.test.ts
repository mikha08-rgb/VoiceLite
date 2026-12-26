import assert from 'node:assert/strict';
import test from 'node:test';
import Stripe from 'stripe';
import { prisma } from '@/lib/prisma';

// Nothing here reaches Stripe, Resend or a database: the HTTP client, fetch and Prisma are stubbed.
const db = prisma as any;
const httpClient = Object.getPrototypeOf(Stripe.createNodeHttpClient());
const PAGE = 100;

type Session = Record<string, any> & { id: string };
let sessions: Session[] = [];
let licenses: Array<{ id: string; ref?: string; customer?: string; email: string; status: string }> = [];
let created: Array<{ ref: string; email: string }> = [];
let sent: string[] = [];
let queries: URLSearchParams[] = [];

function purchase(n: number | string, charge: object | null = {}, overrides: object = {}): Session {
  return {
    id: `cs_${n}`, object: 'checkout.session', status: 'complete', payment_status: 'paid', mode: 'payment',
    metadata: {}, created: 1700000000, amount_total: 2000, subscription: null,
    customer: `cus_${n}`, customer_email: null, customer_details: { email: `Buyer${n}@example.com` },
    payment_intent: { id: `pi_${n}`, latest_charge: charge && { id: `ch_${n}`, refunded: false, disputed: false, ...charge } },
    ...overrides,
  };
}

test.beforeEach((t: any) => {
  process.env.STRIPE_SECRET_KEY = 'sk_test_stub';
  process.env.RESEND_API_KEY = 're_stub';
  process.env.RESEND_FROM_EMAIL = 'VoiceLite <test@example.com>';
  delete process.env.DRY_RUN;
  sessions = []; licenses = []; created = []; sent = []; queries = [];
  t.mock.method(console, 'log', () => {});

  httpClient.makeRequest = async (_host: string, _port: string, path: string) => {
    const url = new URL(path, 'https://stripe.invalid');
    assert.equal(url.pathname, '/v1/checkout/sessions');
    queries.push(url.searchParams);
    const status = url.searchParams.get('status');
    const all = sessions.filter(session => !status || session.status === status);
    const start = all.findIndex(session => session.id === url.searchParams.get('starting_after')) + 1;
    const json = { object: 'list', url: '/v1/checkout/sessions', data: all.slice(start, start + PAGE), has_more: start + PAGE < all.length };
    return { getStatusCode: () => 200, getHeaders: () => ({}), getRawResponse: () => ({}), toJSON: async () => json };
  };
  globalThis.fetch = async (_url, init) => {
    sent.push(JSON.parse(String(init!.body)).to);
    return Response.json({ id: 'email_test' });
  };
  db.$disconnect = async () => {};
  db.license.findFirst = async ({ where }: any) => licenses.find(license => where.OR
    ? where.OR.some((rule: any) => rule.stripePaymentIntentId?.in.includes(license.ref))
    : license.customer === where.stripeCustomerId) ?? null;
  db.license.count = async ({ where }: any) => licenses.filter(license => license.email === where.email).length;
  db.licenseEvent.create = async ({ data }: any) => data;
  db.$transaction = async (work: (tx: any) => Promise<unknown>) => work({
    user: { upsert: async () => ({ id: 'user_1' }) },
    license: {
      upsert: async ({ where, create }: any) => {
        created.push({ ref: where.stripePaymentIntentId, email: create.email });
        return { id: 'license_new', licenseKey: 'VL-TESTXX-TESTXX-TESTXX' };
      },
    },
  });
});

const run = async (dryRun?: boolean) =>
  (await import('../../scripts/fix-stripe-webhooks')).fixMissingWebhooks(dryRun);

test('reconciler finds a missed purchase beyond the first page and ignores abandoned checkouts', async () => {
  sessions = Array.from({ length: 205 }, (_, i) => purchase(i));
  licenses = sessions.slice(0, 204).map(session => ({
    id: session.id, ref: session.payment_intent.id, customer: session.customer, email: 'x@example.com', status: 'ACTIVE' }));
  sessions.push(purchase('open', null, { status: 'expired', payment_status: 'unpaid', payment_intent: null }));

  await run(false);
  assert.deepEqual(created, [{ ref: 'pi_204', email: 'buyer204@example.com' }]);
  assert.deepEqual(sent, ['Buyer204@example.com']);
  assert.equal(queries.length, 3);
  assert.equal(queries[0].get('expand[0]'), 'data.payment_intent.latest_charge');
});

test('reconciler creates licenses only for unlicensed payments that were not fully refunded', async () => {
  sessions = [
    purchase('second', {}, { customer: 'cus_repeat' }), // same customer bought before
    purchase('partial', { amount_refunded: 500 }),
    purchase('promo', null, { payment_intent: null, amount_total: 0, payment_status: 'no_payment_required' }),
    purchase('refunded', { refunded: true }),
    purchase('revoked', { refunded: true }),
    purchase('manual'),
    purchase('disputed', { disputed: true }),
    purchase('nocharge', null),
    purchase('unpaid', {}, { payment_status: 'unpaid' }),
    purchase('noemail', {}, { customer_details: null }),
    purchase('subscription', null, { mode: 'subscription', payment_intent: null, subscription: 'sub_1' }),
  ];
  licenses = [
    { id: 'first', ref: 'pi_first', customer: 'cus_repeat', email: 'buyersecond@example.com', status: 'ACTIVE' },
    { id: 'revoked', ref: 'pi_revoked', customer: 'cus_other', email: 'a@example.com', status: 'CANCELED' },
    { id: 'manual', ref: 'pi_manual', customer: 'manual', email: 'corrected@example.com', status: 'ACTIVE' },
  ];

  await run(false);
  assert.deepEqual(created.map(license => license.ref), ['pi_second', 'pi_partial', 'cs_promo']);
  assert.equal(sent.length, 3);
});

test('reconciler changes nothing unless told to', async () => {
  sessions = [purchase(1)];
  await run();
  assert.deepEqual([created, sent], [[], []]);
});

test('verify-email-fix does not email a customer by default', async () => {
  db.licenseEvent.findMany = async ({ where }: any) => where.type.in.includes('email_failed') ? [{
    createdAt: new Date(), metadata: null, license: { email: 'buyer@example.com', licenseKey: 'VL-TEST', status: 'ACTIVE' },
  }] : [];
  const finished = new Promise<void>(resolve => { db.$disconnect = async () => resolve(); });
  await import('../../scripts/verify-email-fix');
  await finished;
  assert.deepEqual(sent, []);
});
