import assert from 'node:assert/strict';
import test from 'node:test';
import { NextRequest } from 'next/server';
import { prisma } from '@/lib/prisma';

const ADMIN_TOKEN = 'test-admin-token-0123456789';
const db = prisma as any;
let lookups: string[] = [];
let stored: string[] = [];
let sentTo: string[] = [];
let requests = 0;
type Handler = (request: NextRequest) => Promise<Response>;
let processPayment: Handler;
let getLicense: Handler;
let POST: Handler;

test.before(async () => {
  // lib/ratelimit starts a cleanup interval on import that would keep this process alive.
  const realSetInterval = globalThis.setInterval;
  globalThis.setInterval = ((...args: Parameters<typeof setInterval>) =>
    realSetInterval(...args).unref()) as typeof setInterval;
  ({ POST } = await import('./route'));
  globalThis.setInterval = realSetInterval;
  ({ POST: processPayment } = await import('../../admin/process-payment/route'));
  ({ POST: getLicense } = await import('../../admin/get-license/route'));
});

function post(path: string, body: unknown) {
  return new NextRequest(`http://localhost${path}`, {
    method: 'POST',
    body: JSON.stringify(body),
    // A new address per request keeps the hourly rate limit out of the way.
    headers: { 'x-admin-token': ADMIN_TOKEN, 'x-real-ip': `10.0.0.${++requests}` },
  });
}

test.beforeEach(() => {
  process.env.ADMIN_SECRET_TOKEN = ADMIN_TOKEN;
  process.env.RESEND_API_KEY = 're_route_test';
  process.env.RESEND_FROM_EMAIL = 'VoiceLite <test@example.com>';
  lookups = [];
  stored = [];
  sentTo = [];
  globalThis.fetch = async (_url, init) => {
    sentTo.push(JSON.parse(String(init!.body)).to);
    return Response.json({ id: 'email_test' });
  };
  db.license.findFirst = async ({ where }: any) => {
    lookups.push(where.email);
    return { id: 'license_1', licenseKey: 'VL-TEST', email: where.email, status: 'ACTIVE' };
  };
  db.licenseEvent.create = async ({ data }: any) => data;
  db.$transaction = async (work: (tx: any) => Promise<unknown>) => work({
    user: { upsert: async () => ({ id: 'user_1' }) },
    license: {
      upsert: async ({ create }: any) => {
        stored.push(create.email);
        return { id: 'license_1', ...create };
      },
    },
  });
});

for (const [address, expected] of [
  ["Pat.O'Brien@example.com", "pat.o'brien@example.com"],
  ['you&me@example.com', 'you&me@example.com'],
  ['José@example.com', 'josé@example.com'],
  ['info@bücher.example', 'info@xn--bcher-kva.example'],
  [' buyer@example.com ', 'buyer@example.com'],
]) {
  test(`${address} can be issued by an admin, looked up and recovered`, async () => {
    const issued = await processPayment(post('/api/admin/process-payment', { email: address, paymentIntentId: 'pi_1' }));
    const found = await getLicense(post('/api/admin/get-license', { email: address }));
    const recovered = await POST(post('/api/licenses/retrieve', { email: address }));

    assert.deepEqual([issued.status, found.status, recovered.status], [200, 200, 200]);
    assert.deepEqual(stored, [expected]);
    assert.deepEqual(lookups, [expected, expected]);
    assert.deepEqual(sentTo.map(to => to.toLowerCase()), [expected, expected]);
  });
}

test('unusable addresses are still rejected with 400', async () => {
  for (const email of ['', '   ', 'nope', '@example.com', 'buyer@', 'a b@example.com', 'a\u0000@example.com', `${'a'.repeat(320)}@example.com`, 42, null]) {
    assert.equal((await processPayment(post('/api/admin/process-payment', { email, paymentIntentId: 'pi_1' }))).status, 400);
    assert.equal((await getLicense(post('/api/admin/get-license', { email }))).status, 400);
    assert.equal((await POST(post('/api/licenses/retrieve', { email }))).status, 400);
  }
  assert.deepEqual([stored, lookups, sentTo], [[], [], []]);
});

// Applies the same filter and order Postgres would.
function seedLicenses(rows: Array<{ id: string; status: string; expiresAt?: Date; createdAt: number }>) {
  db.license.findFirst = async ({ where }: any) => rows
    .filter(row => row.status === (where.status ?? row.status))
    .filter(row => !where.OR || where.OR.some((rule: any) =>
      rule.expiresAt === null ? !row.expiresAt : !!row.expiresAt && row.expiresAt >= rule.expiresAt.gte))
    .sort((a, b) => b.createdAt - a.createdAt)
    .map(row => ({ ...row, licenseKey: `KEY-${row.id}`, email: where.email }))[0] ?? null;
}

test('retrieval sends the newest usable license, not a newer dead one', async () => {
  const bodies: string[] = [];
  globalThis.fetch = async (_url, init) => {
    bodies.push(String(init!.body));
    return Response.json({ id: 'email_test' });
  };
  seedLicenses([
    { id: 'older', status: 'ACTIVE', createdAt: 1 },
    { id: 'usable', status: 'ACTIVE', createdAt: 2 },
    { id: 'lapsed', status: 'ACTIVE', expiresAt: new Date(0), createdAt: 3 },
    { id: 'refunded', status: 'CANCELED', createdAt: 4 },
  ]);

  assert.equal((await POST(post('/api/licenses/retrieve', { email: 'buyer@example.com' }))).status, 200);
  assert.equal(bodies.length, 1);
  assert.match(bodies[0], /KEY-usable/);
  assert.doesNotMatch(bodies[0], /KEY-(older|lapsed|refunded)/);
});

test('retrieval answers the same with a usable license, only dead ones, or none', async () => {
  const answers: unknown[] = [];
  for (const rows of [
    [{ id: 'usable', status: 'ACTIVE', createdAt: 1 }],
    [{ id: 'refunded', status: 'CANCELED', createdAt: 1 }, { id: 'ended', status: 'EXPIRED', createdAt: 2 }],
    [],
  ]) {
    seedLicenses(rows);
    const response = await POST(post('/api/licenses/retrieve', { email: 'buyer@example.com' }));
    answers.push([response.status, await response.json()]);
  }
  assert.deepEqual(answers[1], answers[0]);
  assert.deepEqual(answers[2], answers[0]);
  assert.equal(sentTo.length, 1);
});

test('the fourth retrieval from one address within an hour gets a 429', async () => {
  const statuses: number[] = [];
  for (let i = 0; i < 4; i++) {
    const request = post('/api/licenses/retrieve', { email: 'buyer@example.com' });
    request.headers.set('x-real-ip', '10.9.9.9');
    statuses.push((await POST(request)).status);
  }
  assert.deepEqual(statuses, [200, 200, 200, 429]);
});
