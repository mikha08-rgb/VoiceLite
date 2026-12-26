import assert from 'node:assert/strict';
import test, { type TestContext } from 'node:test';
import { NextRequest } from 'next/server';
import Stripe from 'stripe';
import { prisma } from '@/lib/prisma';
import { POST } from './route';

const WEBHOOK_SECRET = 'whsec_route_test';

type WebhookRow = {
  eventId: string;
  seenAt: Date;
  processedAt: Date;
};

type MockState = {
  webhookRows: Map<string, WebhookRow>;
  licenseUpserts: number;
  licenseEmails: string[];
  userEmails: string[];
  licenseUpdates: Array<Record<string, unknown>>;
  licenseEvents: Array<{ type: string; licenseId: string }>;
};

type SentEmail = { to: string; html: string; text: string };

// Every Stripe API call of the route lands here, so no test reaches the network.
const stripeHttp = Object.getPrototypeOf(Stripe.createNodeHttpClient());
const RECEIPT_URL = 'https://pay.stripe.com/receipts/payment/test';
let stripeCalls: string[] = [];
let stripeAnswer: () => Promise<object>;

function makeEvent(type: string, object: Record<string, unknown>, id: string): Stripe.Event {
  return {
    id,
    object: 'event',
    api_version: '2025-09-30.clover',
    created: Math.floor(Date.now() / 1000),
    data: { object } as Stripe.Event.Data,
    livemode: false,
    pending_webhooks: 1,
    request: null,
    type,
  } as Stripe.Event;
}

function makeRequest(event: Stripe.Event): NextRequest {
  const payload = JSON.stringify(event);
  const signature = Stripe.webhooks.generateTestHeaderString({
    payload,
    secret: WEBHOOK_SECRET,
  });

  return new NextRequest('http://localhost/api/webhook', {
    method: 'POST',
    body: payload,
    headers: {
      'content-type': 'application/json',
      'stripe-signature': signature,
    },
  });
}

function installPrismaMocks(): MockState {
  const db = prisma as any;
  const state: MockState = {
    webhookRows: new Map(),
    licenseUpserts: 0,
    licenseEmails: [],
    userEmails: [],
    licenseUpdates: [],
    licenseEvents: [],
  };

  db.webhookEvent.create = async ({ data }: any) => {
    if (state.webhookRows.has(data.eventId)) {
      throw Object.assign(new Error('duplicate event'), { code: 'P2002' });
    }
    state.webhookRows.set(data.eventId, { ...data });
    return data;
  };
  db.webhookEvent.findUnique = async ({ where }: any) => state.webhookRows.get(where.eventId) ?? null;
  // Same conditions Postgres applies atomically in the stale-claim takeover.
  db.webhookEvent.updateMany = async ({ where, data }: any) => {
    const row = state.webhookRows.get(where.eventId);
    if (!row || row.processedAt.getTime() !== where.processedAt.getTime() || !(row.seenAt < where.seenAt.lt)) {
      return { count: 0 };
    }
    state.webhookRows.set(where.eventId, { ...row, ...data });
    return { count: 1 };
  };
  db.webhookEvent.delete = async ({ where }: any) => {
    state.webhookRows.delete(where.eventId);
    return {};
  };
  db.webhookEvent.update = async ({ where, data }: any) => {
    const existing = state.webhookRows.get(where.eventId);
    if (!existing) throw new Error('missing webhook row');
    const updated = { ...existing, ...data };
    state.webhookRows.set(where.eventId, updated);
    return updated;
  };

  // The default makes checkout tests skip actual email delivery while still
  // exercising the fulfillment path and its audit event.
  db.licenseEvent.findFirst = async () => ({ createdAt: new Date() });
  db.licenseEvent.create = async ({ data }: any) => {
    state.licenseEvents.push({ type: data.type, licenseId: data.licenseId });
    return data;
  };
  db.license.findUnique = async () => null;
  db.license.findFirst = async () => ({ id: 'license_refund' });
  db.license.update = async ({ where, data }: any) => {
    state.licenseUpdates.push({ where, data });
    return { id: where.id, ...data };
  };
  db.$transaction = async (work: (tx: any) => Promise<unknown>) => {
    state.licenseUpserts += 1;
    return work({
      user: {
        upsert: async ({ create }: any) => {
          state.userEmails.push(create.email);
          return { id: 'user_1' };
        },
      },
      license: {
        upsert: async ({ create }: any) => {
          state.licenseEmails.push(create.email);
          return { id: 'license_checkout', licenseKey: 'VL-TESTXX-TESTXX-TESTXX' };
        },
      },
    });
  };

  return state;
}

function lifetimeCheckout(id: string, overrides: Record<string, unknown> = {}): Stripe.Event {
  return makeEvent('checkout.session.completed', {
    id: `cs_${id}`,
    object: 'checkout.session',
    customer: 'cus_test',
    customer_email: 'buyer@example.com',
    metadata: { plan: 'lifetime' },
    mode: 'payment',
    payment_intent: `pi_${id}`,
    amount_total: 2000,
    ...overrides,
  }, id);
}

// Lets the license email go out for real up to the HTTP call, which is captured here.
function captureEmails(t: TestContext, state: MockState): SentEmail[] {
  const sent: SentEmail[] = [];
  process.env.RESEND_API_KEY = 're_route_test';
  process.env.RESEND_FROM_EMAIL = 'VoiceLite <test@example.com>';
  t.after(() => {
    delete process.env.RESEND_API_KEY;
    delete process.env.RESEND_FROM_EMAIL;
  });
  t.mock.method(globalThis, 'fetch', async (_url: unknown, init: RequestInit) => {
    sent.push(JSON.parse(String(init.body)));
    return Response.json({ id: 'email_test' });
  });
  (prisma as any).licenseEvent.findFirst = async () =>
    state.licenseEvents.some(event => event.type === 'email_sent') ? { createdAt: new Date() } : null;
  return sent;
}

function seedClaim(state: MockState, eventId: string, ageMs: number) {
  state.webhookRows.set(eventId, {
    eventId,
    seenAt: new Date(Date.now() - ageMs),
    processedAt: new Date(0),
  });
}

test.before(() => {
  process.env.STRIPE_SECRET_KEY = 'sk_test_route';
  process.env.STRIPE_WEBHOOK_SECRET = WEBHOOK_SECRET;
  stripeHttp.makeRequest = async (_host: string, _port: string, path: string) => {
    stripeCalls.push(path);
    const json = await stripeAnswer();
    return { getStatusCode: () => 200, getHeaders: () => ({}), getRawResponse: () => ({}), toJSON: async () => json };
  };
});

test.beforeEach(() => {
  stripeCalls = [];
  stripeAnswer = async () => ({ id: 'pi_test', latest_charge: { id: 'ch_test', receipt_url: RECEIPT_URL } });
});

test('duplicate delivery fulfills once and returns the cached result', async () => {
  const state = installPrismaMocks();
  const event = lifetimeCheckout('evt_duplicate');

  const first = await POST(makeRequest(event));
  const second = await POST(makeRequest(event));

  assert.equal(first.status, 200);
  assert.equal(second.status, 200);
  assert.equal((await second.json()).cached, true);
  assert.equal(state.licenseUpserts, 1);
});

test('partial refund keeps the license while a full refund revokes it', async () => {
  const state = installPrismaMocks();
  const partial = makeEvent('charge.refunded', {
    id: 'ch_partial',
    object: 'charge',
    payment_intent: 'pi_partial',
    amount: 2000,
    amount_refunded: 500,
  }, 'evt_partial_refund');
  const full = makeEvent('charge.refunded', {
    id: 'ch_full',
    object: 'charge',
    payment_intent: 'pi_full',
    amount: 2000,
    amount_refunded: 2000,
  }, 'evt_full_refund');

  assert.equal((await POST(makeRequest(partial))).status, 200);
  assert.equal(state.licenseUpdates.length, 0);
  assert.deepEqual(state.licenseEvents.map(event => event.type), ['charge_partially_refunded']);

  assert.equal((await POST(makeRequest(full))).status, 200);
  assert.equal(state.licenseUpdates.length, 1);
  assert.deepEqual(state.licenseEvents.map(event => event.type), [
    'charge_partially_refunded',
    'revoked',
  ]);
});

test('DB failure before license creation returns 500 and releases the claim', async () => {
  const state = installPrismaMocks();
  (prisma as any).$transaction = async () => {
    state.licenseUpserts += 1;
    throw new Error('database unavailable before license create');
  };
  const event = lifetimeCheckout('evt_db_before_create');

  const response = await POST(makeRequest(event));

  assert.equal(response.status, 500);
  assert.equal(state.licenseUpserts, 1);
  assert.equal(state.webhookRows.has(event.id), false);
});

test('DB failure after license creation but before email returns 500 and releases the claim', async () => {
  const state = installPrismaMocks();
  (prisma as any).licenseEvent.findFirst = async () => {
    throw new Error('database unavailable during email rate-limit check');
  };
  const event = lifetimeCheckout('evt_db_before_email');

  const response = await POST(makeRequest(event));

  assert.equal(response.status, 500);
  assert.equal(state.licenseUpserts, 1);
  assert.equal(state.webhookRows.has(event.id), false);
});

test('DB failure while recording an email failure returns 500 and releases the claim', async () => {
  const state = installPrismaMocks();
  (prisma as any).licenseEvent.findFirst = async () => null;
  (prisma as any).licenseEvent.create = async ({ data }: any) => {
    if (data.type === 'email_failed') {
      throw new Error('database unavailable recording email failure');
    }
    return data;
  };
  delete process.env.RESEND_FROM_EMAIL;
  const event = lifetimeCheckout('evt_db_record_email_failure');

  const response = await POST(makeRequest(event));

  assert.equal(response.status, 500);
  assert.equal(state.licenseUpserts, 1);
  assert.equal(state.webhookRows.has(event.id), false);
});

for (const [name, address, stored] of [
  ['apostrophe', "Pat.O'Brien@example.com", "pat.o'brien@example.com"],
  ['ampersand', 'you&me@example.com', 'you&me@example.com'],
  ['accented letter', 'José@example.com', 'josé@example.com'],
  ['accented domain', 'info@bücher.example', 'info@xn--bcher-kva.example'],
  ['surrounding spaces', ' buyer@example.com ', 'buyer@example.com'],
]) {
  test(`checkout email with ${name} gets a license and an email`, async (t) => {
    const state = installPrismaMocks();
    const sent = captureEmails(t, state);
    const event = lifetimeCheckout(`evt_email_${name}`, {
      customer_email: null,
      customer_details: { email: address },
    });

    const response = await POST(makeRequest(event));

    assert.equal(response.status, 200);
    assert.equal((await response.json()).ignored, undefined);
    assert.deepEqual(state.licenseEmails, [stored]);
    assert.deepEqual(state.userEmails, [stored]);
    assert.deepEqual(sent.map(mail => mail.to.toLowerCase()), [stored]);
  });
}

for (const [name, address] of [
  ['missing', null],
  ['blank', '  '],
  ['without @', 'buyer.example.com'],
  ['with a line break', 'buyer@example.com\nbcc@example.com'],
]) {
  test(`checkout email ${name} is acknowledged without creating a license`, async () => {
    const state = installPrismaMocks();
    const event = lifetimeCheckout(`evt_bad_email_${name}`, {
      customer_email: null,
      customer_details: { email: address },
    });

    const response = await POST(makeRequest(event));
    assert.equal(response.status, 200);
    assert.equal((await response.json()).ignored, true);
    assert.equal(state.licenseUpserts, 0);
  });
}

for (const status of ['CANCELED', 'EXPIRED']) {
  test(`late checkout retry leaves a ${status} license alone`, async (t) => {
    const state = installPrismaMocks();
    const sent = captureEmails(t, state);
    (prisma as any).license.findUnique = async () => ({
      id: 'license_old', licenseKey: 'VL-TESTXX-TESTXX-TESTXX', email: 'buyer@example.com', status,
    });

    assert.equal((await POST(makeRequest(lifetimeCheckout(`evt_late_${status}`)))).status, 200);
    assert.equal(state.licenseUpserts, 0);
    assert.equal(state.licenseUpdates.length, 0);
    assert.equal(sent.length, 0);
  });
}

test('checkout retry keeps a hand-corrected email and sends the key there', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const lookups: unknown[] = [];
  (prisma as any).license.findUnique = async ({ where }: any) => {
    lookups.push(where);
    return { id: 'license_old', licenseKey: 'VL-TESTXX-TESTXX-TESTXX', email: 'corrected@example.com', status: 'ACTIVE' };
  };

  assert.equal((await POST(makeRequest(lifetimeCheckout('evt_corrected')))).status, 200);
  assert.deepEqual(lookups, [{ stripePaymentIntentId: 'pi_evt_corrected' }]);
  assert.equal(state.licenseUpserts, 0);
  assert.deepEqual(sent.map(mail => mail.to), ['corrected@example.com']);
});

test('the key email of a new purchase carries one receipt, also when the event is delivered twice', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const event = lifetimeCheckout('evt_receipt', { currency: 'usd' });
  event.created = Date.UTC(2026, 11, 25, 12) / 1000;

  assert.equal((await POST(makeRequest(event))).status, 200);
  assert.equal((await POST(makeRequest(event))).status, 200);

  assert.equal(sent.length, 1);
  for (const body of [sent[0].html, sent[0].text]) {
    for (const part of ['VL-TESTXX-TESTXX-TESTXX', '$20.00', 'December 25, 2026 (UTC)', 'cs_evt_receipt', RECEIPT_URL]) {
      assert.ok(body.includes(part), part);
    }
  }
  assert.equal(stripeCalls.length, 1);
  assert.ok(stripeCalls[0].startsWith('/v1/payment_intents/pi_evt_receipt?'));
});

for (const [name, answer] of [
  ['fails', async () => { throw new Error('Stripe is down'); }],
  ['never answers', () => new Promise<object>(() => {})],
  ['has no charge', async () => ({ id: 'pi_test', latest_charge: null })],
] as const) {
  test(`the key and the amount paid still go out when the Stripe receipt lookup ${name}`, async (t) => {
    const state = installPrismaMocks();
    const sent = captureEmails(t, state);
    stripeAnswer = answer;
    const started = Date.now();

    const response = await POST(makeRequest(lifetimeCheckout(`evt_receipt_${name}`, { currency: 'usd' })));

    assert.equal(response.status, 200);
    assert.ok(Date.now() - started < 5000);
    assert.equal(stripeCalls.length, 1);
    assert.equal(sent.length, 1);
    assert.ok(sent[0].text.includes('VL-TESTXX-TESTXX-TESTXX'));
    assert.ok(sent[0].text.includes('$20.00'));
    assert.ok(!sent[0].html.includes('pay.stripe.com'));
  });
}

test('an amount that cannot be shown correctly is left out and the key still goes out', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);

  // Paid in the buyer's own currency: amount_total is then not what the card was charged.
  await POST(makeRequest(lifetimeCheckout('evt_local_currency', {
    currency: 'usd', presentment_details: { presentment_amount: 1850, presentment_currency: 'eur' },
  })));
  state.licenseEvents.length = 0;
  await POST(makeRequest(lifetimeCheckout('evt_bad_currency', { currency: '?' })));

  assert.equal(sent.length, 2);
  for (const mail of sent) {
    assert.ok(mail.text.includes('VL-TESTXX-TESTXX-TESTXX'));
    assert.ok(!mail.text.includes('Total paid'));
  }
  assert.ok(sent[0].text.includes(RECEIPT_URL));
});

test('a free promo order gets a $0.00 receipt without asking Stripe', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);

  await POST(makeRequest(lifetimeCheckout('evt_free', { payment_intent: null, amount_total: 0, currency: 'usd' })));

  assert.equal(sent.length, 1);
  assert.ok(sent[0].text.includes('Total paid: $0.00'));
  assert.equal(stripeCalls.length, 0);
});

test('a delivered key email is not sent again when only noting it in the database fails', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const db = prisma as any;
  const record = db.licenseEvent.create;
  db.licenseEvent.create = async (args: any) => {
    if (args.data.type === 'email_sent') throw new Error('database unavailable');
    return record(args);
  };
  const event = lifetimeCheckout('evt_unrecorded_email');

  assert.equal((await POST(makeRequest(event))).status, 200);
  assert.equal((await POST(makeRequest(event))).status, 200);
  assert.equal(sent.length, 1);
});

test('replay of a completed event returns 200 however old it is', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const event = lifetimeCheckout('evt_completed_replay');
  state.webhookRows.set(event.id, {
    eventId: event.id,
    seenAt: new Date(Date.now() - 60 * 60 * 1000),
    processedAt: new Date(Date.now() - 60 * 60 * 1000),
  });

  const response = await POST(makeRequest(event));

  assert.equal(response.status, 200);
  assert.equal((await response.json()).cached, true);
  assert.equal(state.licenseUpserts, 0);
  assert.equal(sent.length, 0);
});

test('retry of a recent unfinished claim is refused without processing it', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const event = lifetimeCheckout('evt_unfinished_claim');
  seedClaim(state, event.id, 60 * 1000);

  const response = await POST(makeRequest(event));

  assert.equal(response.status, 409);
  assert.equal(state.licenseUpserts, 0);
  assert.equal(sent.length, 0);
});

test('failed attempt whose claim could not be released is refused, then taken over once stale', async (t) => {
  const state = installPrismaMocks();
  const sent = captureEmails(t, state);
  const db = prisma as any;
  const workingTransaction = db.$transaction;
  db.$transaction = async () => { throw new Error('database unavailable'); };
  db.webhookEvent.delete = async () => { throw new Error('database unavailable'); };
  const event = lifetimeCheckout('evt_unreleased_claim');

  assert.equal((await POST(makeRequest(event))).status, 500);
  db.$transaction = workingTransaction;
  assert.equal((await POST(makeRequest(event))).status, 409);

  state.webhookRows.get(event.id)!.seenAt = new Date(Date.now() - 6 * 60 * 1000);
  assert.equal((await POST(makeRequest(event))).status, 200);
  assert.equal((await (await POST(makeRequest(event))).json()).cached, true);
  assert.equal(state.licenseUpserts, 1);
  assert.equal(sent.length, 1);
});

test('claim released between the insert and the read is refused', async () => {
  const state = installPrismaMocks();
  const event = lifetimeCheckout('evt_vanished_claim');
  seedClaim(state, event.id, 1000);
  (prisma as any).webhookEvent.findUnique = async () => null;

  assert.equal((await POST(makeRequest(event))).status, 409);
  assert.equal(state.licenseUpserts, 0);
});

for (const [name, staleClaim] of [['first deliveries', false], ['stale claim takeovers', true]] as const) {
  test(`two simultaneous ${name} fulfill and email once`, async (t) => {
    const state = installPrismaMocks();
    const sent = captureEmails(t, state);
    const event = lifetimeCheckout(`evt_simultaneous_${staleClaim}`);
    if (staleClaim) seedClaim(state, event.id, 6 * 60 * 1000);

    const responses = await Promise.all([POST(makeRequest(event)), POST(makeRequest(event))]);

    assert.deepEqual(responses.map(response => response.status).sort(), [200, 409]);
    assert.equal(state.licenseUpserts, 1);
    assert.equal(sent.length, 1);

    const replay = await POST(makeRequest(event));
    assert.equal(replay.status, 200);
    assert.equal((await replay.json()).cached, true);
    assert.equal(state.licenseUpserts, 1);
    assert.equal(sent.length, 1);
  });
}
