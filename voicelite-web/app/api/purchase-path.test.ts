import assert from 'node:assert/strict';
import test, { type TestContext } from 'node:test';
import { NextRequest } from 'next/server';
import Stripe from 'stripe';
import { prisma } from '@/lib/prisma';
import { POST as webhook } from './webhook/route';
import { GET as salesCheck } from './admin/sales-check/route';
import { POST as processPayment } from './admin/process-payment/route';
import { POST as getLicense } from './admin/get-license/route';

// The real routes against one shared fake of Stripe, Resend and the database.
const SECRET = 'whsec_purchase_path';
const CHECK_TOKEN = 'check-token-for-the-purchase-path';
const ADMIN_TOKEN = 'admin-token-for-the-purchase-path';
const DAY = 24 * 60 * 60;
const TWO_HOURS_AGO = Math.floor(Date.now() / 1000) - 2 * 60 * 60;
const db = prisma as any;
const stripeHttp = Object.getPrototypeOf(Stripe.createNodeHttpClient());

type Row = Record<string, any>;
let sessions: Row[];
let licenses: Row[];
let events: Row[];
let claims: Map<string, Row>;
let mails: Array<{ id: string; to: string; state: string }>;
let mailError: { status: number; name: string } | null;
let lookupError: { status: number; name: string } | null;
let databaseDown: boolean;
let stripeDown: boolean;

const query = (work: (args: any) => unknown) => async (args: any) => {
  if (databaseDown) throw new Error('database unavailable');
  return work(args);
};
const byPayment = (ref: string) => licenses.find(license => license.stripePaymentIntentId === ref) ?? null;
const newest = (rows: Row[]) => [...rows].reverse();

test.beforeEach((t) => {
  sessions = []; licenses = []; events = []; claims = new Map(); mails = [];
  mailError = lookupError = null;
  databaseDown = stripeDown = false;
  Object.assign(process.env, {
    STRIPE_SECRET_KEY: 'sk_test_path', STRIPE_WEBHOOK_SECRET: SECRET,
    RESEND_API_KEY: 're_path', RESEND_FROM_EMAIL: 'VoiceLite <test@example.com>',
    SALES_CHECK_TOKEN: CHECK_TOKEN, ADMIN_SECRET_TOKEN: ADMIN_TOKEN,
  });
  for (const method of ['log', 'warn', 'error'] as const) (t as TestContext).mock.method(console, method, () => {});
  // Skips the pauses between email attempts.
  const realTimeout = globalThis.setTimeout;
  (t as TestContext).mock.method(globalThis, 'setTimeout', (work: any, ms: number, ...args: any[]) => realTimeout(work, ms > 2999 ? ms : 0, ...args));

  stripeHttp.makeRequest = async (_host: string, _port: string, path: string) => {
    if (stripeDown) throw new Error('Stripe is down');
    const url = new URL(path, 'https://stripe.invalid');
    const since = Number(url.searchParams.get('created[gte]'));
    const json = url.pathname === '/v1/checkout/sessions'
      ? { object: 'list', url: url.pathname, has_more: false, data: sessions.filter(session => session.created >= since) }
      : { id: 'pi', latest_charge: null };
    return { getStatusCode: () => 200, getHeaders: () => ({}), getRawResponse: () => ({}), toJSON: async () => json };
  };
  (t as TestContext).mock.method(globalThis, 'fetch', async (url: unknown, init: RequestInit) => {
    const failure = init.method === 'POST' ? mailError : lookupError;
    if (failure) {
      return Response.json({ statusCode: failure.status, name: failure.name, message: 'refused' }, { status: failure.status });
    }
    if (init.method === 'POST') {
      const mail = { id: `mail_${mails.length}`, to: JSON.parse(String(init.body)).to, state: 'delivered' };
      mails.push(mail);
      return Response.json({ id: mail.id });
    }
    return Response.json({ id: 'mail', last_event: mails.find(mail => String(url).endsWith(`/${mail.id}`))!.state });
  });

  db.webhookEvent.create = query(({ data }) => {
    if (claims.has(data.eventId)) throw Object.assign(new Error('duplicate'), { code: 'P2002' });
    claims.set(data.eventId, { ...data });
  });
  db.webhookEvent.findUnique = query(({ where }) => claims.get(where.eventId) ?? null);
  db.webhookEvent.update = query(({ where, data }) => Object.assign(claims.get(where.eventId)!, data));
  db.webhookEvent.delete = query(({ where }) => claims.delete(where.eventId));
  db.license.findUnique = query(({ where }) => byPayment(where.stripePaymentIntentId));
  db.license.findFirst = query(({ where }) => {
    const refs = where.stripePaymentIntentId?.in ?? [where.stripePaymentIntentId];
    const found = newest(licenses).find(license => where.email
      ? license.email === where.email && (!where.status || license.status === where.status)
      : refs.includes(license.stripePaymentIntentId));
    return found ? {
      ...found,
      events: newest(events).filter(event => event.licenseId === found.id && event.type.startsWith('email_') && event.type !== 'email_failed'),
    } : null;
  });
  db.license.update = query(({ where, data }) => Object.assign(licenses.find(license => license.id === where.id)!, data));
  db.licenseEvent.create = query(({ data }) => { events.push({ createdAt: new Date(), ...data }); });
  db.licenseEvent.findFirst = query(({ where }) => newest(events).find(event =>
    event.licenseId === where.licenseId && event.type === where.type && event.createdAt >= where.createdAt.gte) ?? null);
  db.$transaction = query(work => work({
    user: { upsert: async () => ({ id: 'user' }) },
    license: {
      upsert: async ({ where, create, update }: any) => {
        const existing = byPayment(where.stripePaymentIntentId);
        if (existing) {
          return Object.assign(existing, Object.fromEntries(Object.entries(update).filter(([, value]) => value !== undefined)));
        }
        const license = { id: `license_${licenses.length}`, ...create };
        licenses.push(license);
        return license;
      },
    },
  }));
});

/** A buyer finishes the Stripe checkout. Returns the event that Stripe then delivers. */
function buy(n: string, session: Row = {}, charge: Row = {}) {
  const row = {
    id: `cs_${n}`, object: 'checkout.session', status: 'complete', payment_status: 'paid', mode: 'payment', metadata: {},
    created: TWO_HOURS_AGO, amount_total: 2000, currency: 'usd', customer: `cus_${n}`,
    customer_details: { email: `${n}@example.com` },
    payment_intent: { id: `pi_${n}`, latest_charge: { id: `ch_${n}`, created: TWO_HOURS_AGO, refunded: false, ...charge } },
    ...session,
  } as Row;
  sessions.push(row);
  return stripeEvent(`evt_${n}`, 'checkout.session.completed', { ...row, payment_intent: row.payment_intent?.id ?? null });
}

function refund(n: string) {
  sessions.find(session => session.id === `cs_${n}`)!.payment_intent.latest_charge.refunded = true;
  return stripeEvent(`evt_refund_${n}`, 'charge.refunded', { id: `ch_${n}`, payment_intent: `pi_${n}`, amount: 2000, amount_refunded: 2000 });
}

const stripeEvent = (id: string, type: string, object: Row) => ({ id, object: 'event', type, created: TWO_HOURS_AGO, data: { object } });

async function deliver(event: object): Promise<number> {
  const payload = JSON.stringify(event);
  const signature = Stripe.webhooks.generateTestHeaderString({ payload, secret: SECRET });
  try {
    return (await webhook(new NextRequest('http://localhost/api/webhook', {
      method: 'POST', body: payload, headers: { 'stripe-signature': signature },
    }))).status;
  } catch {
    return 500; // what Next.js answers
  }
}

const askCheck = (token = CHECK_TOKEN) =>
  salesCheck(new NextRequest('http://localhost/api/admin/sales-check', { headers: { 'x-admin-token': token } }));

const admin = (route: (request: NextRequest) => Promise<Response>, body: object) => route(new NextRequest('http://localhost/api/admin', {
  method: 'POST', body: JSON.stringify(body), headers: { 'x-admin-token': ADMIN_TOKEN },
}));

async function expectCheck(status: number, reasons: string[] = []) {
  const response = await askCheck();
  const body = await response.json();
  assert.deepEqual([response.status, body.problems.map((problem: any) => problem.reason)], [status, reasons]);
  assert.ok(!JSON.stringify(body).includes('@') && !JSON.stringify(body).includes('VL-'), 'names no buyer and no key');
  return body;
}

const NO_LICENSE = 'paid, but no license exists';
const NOT_SENT = 'license exists, but its email was never sent';
const NOT_ARRIVED = 'the license email did not arrive';

test('good sales raise no alert: normal, delivered twice, free promo code, two by one address', async () => {
  const first = buy('normal');
  assert.deepEqual([await deliver(first), await deliver(first)], [200, 200]);
  assert.equal(await deliver(buy('promo', { payment_intent: null, amount_total: 0, payment_status: 'no_payment_required' })), 200);
  assert.equal(await deliver(buy('again', { customer_details: { email: 'normal@example.com' } })), 200);

  assert.deepEqual(mails.map(mail => mail.to), ['normal@example.com', 'promo@example.com', 'normal@example.com']);
  assert.equal(new Set(licenses.map(license => license.licenseKey)).size, 3);
  assert.equal((await expectCheck(200)).bouncesChecked, true);
});

test('a webhook that never came raises the alert until it does', async () => {
  const event = buy('late');
  await expectCheck(409, [NO_LICENSE]);
  assert.equal(await deliver(event), 200);
  await expectCheck(200);
});

test('a paid checkout the webhook gives up on raises the alert', async () => {
  assert.equal(await deliver(buy('noaddress', { customer_details: null })), 200);
  assert.equal(await deliver(buy('nocustomer', { customer: null })), 200);
  await expectCheck(409, [NO_LICENSE, NO_LICENSE]);
});

test('database down: the check says it could not find out, then the retry repairs the sale', async () => {
  const event = buy('dbdown');
  databaseDown = true;
  assert.equal(await deliver(event), 500);
  await expectCheck(503);
  databaseDown = false;
  assert.equal(await deliver(event), 200);
  await expectCheck(200);
  assert.equal(mails.length, 1);
});

test('Resend refusing every email raises the alert until a retry gets through', async () => {
  const event = buy('refused');
  mailError = lookupError = { status: 401, name: 'validation_error' };
  assert.equal(await deliver(event), 500);
  await expectCheck(409, [NOT_SENT]);
  mailError = lookupError = null;
  assert.equal(await deliver(event), 200);
  await expectCheck(200);
  assert.equal(licenses.length, 1);
});

test('a bounced key email raises the alert until the owner sends the key to a working address', async () => {
  await deliver(buy('typo'));
  mails[0].state = 'bounced';
  await expectCheck(409, [NOT_ARRIVED]);

  licenses[0].email = 'right@example.com';
  assert.equal((await admin(getLicense, { email: 'right@example.com', sendEmail: true })).status, 200);
  assert.equal(mails[1].to, 'right@example.com');
  await expectCheck(200);

  mails[1].state = 'suppressed';
  await expectCheck(409, [NOT_ARRIVED]);
});

test('a Resend key that may only send is reported, not alarmed; other lookup failures are not hidden', async () => {
  await deliver(buy('lookup'));
  lookupError = { status: 401, name: 'restricted_api_key' };
  assert.equal((await expectCheck(200)).bouncesChecked, false);
  lookupError = { status: 404, name: 'not_found' };
  await expectCheck(200);
  lookupError = { status: 401, name: 'validation_error' };
  await expectCheck(503);
});

test('a refund that arrives before the purchase ends with a canceled license and no alert', async () => {
  const purchase = buy('early');
  const refunded = refund('early');
  assert.equal(await deliver(refunded), 500); // Stripe tries again
  assert.equal(await deliver(purchase), 200);
  assert.equal(await deliver(refunded), 200);
  assert.equal(licenses[0].status, 'CANCELED');
  await expectCheck(200);
});

test('a dispute keeps the license, and a disputed buyer without one still raises the alert', async () => {
  await deliver(buy('disputed', {}, { disputed: true }));
  assert.equal(await deliver(stripeEvent('evt_dispute', 'charge.dispute.created', { id: 'dp_1', payment_intent: 'pi_disputed' })), 200);
  assert.equal(licenses[0].status, 'ACTIVE');
  await expectCheck(200);
  buy('disputed2', {}, { disputed: true });
  await expectCheck(409, [NO_LICENSE]);
});

test('only sales between an hour and a week old are judged, by payment time', async () => {
  const now = Math.floor(Date.now() / 1000);
  buy('justpaid', { created: now - 20 * 60 * 60 }, { created: now - 60 });
  buy('old', { created: now - 7 * DAY - 7200 }, { created: now - 7 * DAY - 3600 });
  buy('unpaid', { payment_status: 'unpaid' });
  await expectCheck(200);
  buy('slowpayer', { created: now - 7 * DAY - 7200 }, { created: now - 7 * DAY + 3600 });
  await expectCheck(409, [NO_LICENSE]);
});

test('Stripe down or not configured: the check says it could not find out', async () => {
  stripeDown = true;
  await expectCheck(503);
  delete process.env.STRIPE_SECRET_KEY;
  await expectCheck(503);
});

test('the check is off without its own token and does not accept the admin token', async () => {
  assert.equal((await askCheck(ADMIN_TOKEN)).status, 401);
  assert.equal((await askCheck('wrong')).status, 401);
  delete process.env.SALES_CHECK_TOKEN;
  for (const token of [CHECK_TOKEN, ADMIN_TOKEN, '', 'undefined']) assert.equal((await askCheck(token)).status, 401);
});

test('process-payment does not bring back a refunded license', async () => {
  await deliver(buy('gone'));
  await deliver(refund('gone'));
  const before = { ...licenses[0] };

  const response = await admin(processPayment, { email: 'gone@example.com', paymentIntentId: 'pi_gone' });

  assert.equal(response.status, 409);
  assert.deepEqual(licenses[0], before);
  assert.equal(mails.length, 1);
});

test('process-payment keeps the Stripe customer ID unless a new one is given', async () => {
  await deliver(buy('moved'));
  const key = licenses[0].licenseKey;
  assert.equal((await admin(processPayment, { email: 'new@example.com', paymentIntentId: 'pi_moved' })).status, 200);
  assert.deepEqual(
    [licenses.length, licenses[0].licenseKey, licenses[0].email, licenses[0].stripeCustomerId],
    [1, key, 'new@example.com', 'cus_moved']);

  await admin(processPayment, { email: 'new@example.com', paymentIntentId: 'pi_moved', customerId: 'cus_other' });
  assert.equal(licenses[0].stripeCustomerId, 'cus_other');
  await admin(processPayment, { email: 'gift@example.com', paymentIntentId: 'gratis_1' });
  assert.equal(licenses[1].stripeCustomerId, 'manual');
});
