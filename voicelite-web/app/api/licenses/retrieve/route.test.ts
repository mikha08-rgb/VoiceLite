import assert from 'node:assert/strict';
import test from 'node:test';
import { NextRequest } from 'next/server';
import { prisma } from '@/lib/prisma';
import { describeError, logger } from '@/lib/logger';

const ADMIN_TOKEN = 'test-admin-token-0123456789';
const db = prisma as any;
let lookups: string[] = [];
let stored: string[] = [];
let sentTo: string[] = [];
let requests = 0;
type Row = { id: string; status: string; expiresAt?: Date; createdAt: number; lastEmailSentAt?: Date | null };
let rows: Row[] = [];
let events: Array<{ licenseId: string; type: string; metadata: any; createdAt: Date }> = [];
let bodies: string[] = [];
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
    headers: { 'x-admin-token': ADMIN_TOKEN, 'x-real-ip': `10.0.${++requests >> 8}.${requests & 255}` },
  });
}

test.beforeEach(() => {
  process.env.ADMIN_SECRET_TOKEN = ADMIN_TOKEN;
  process.env.RESEND_API_KEY = 're_route_test';
  process.env.RESEND_FROM_EMAIL = 'VoiceLite <test@example.com>';
  lookups = [];
  stored = [];
  sentTo = [];
  bodies = [];
  events = [];
  rows = [{ id: 'license_1', status: 'ACTIVE', createdAt: 1 }];
  globalThis.fetch = async (_url, init) => {
    bodies.push(String(init!.body));
    sentTo.push(JSON.parse(String(init!.body)).to);
    return Response.json({ id: 'email_test' });
  };
  // Apply the same filters, order and limits Postgres would.
  const matching = (where: any, take = Infinity) => rows
    .filter(row => row.status === (where.status ?? row.status))
    .filter(row => !where.OR || where.OR.some((rule: any) =>
      rule.expiresAt === null ? !row.expiresAt : !!row.expiresAt && row.expiresAt >= rule.expiresAt.gte))
    .sort((a, b) => b.createdAt - a.createdAt)
    .map(row => ({ lastEmailSentAt: null, ...row, licenseKey: `KEY-${row.id}`, email: where.email }))
    .slice(0, take);
  db.license.findUnique = async () => null;
  db.license.findFirst = async ({ where }: any) => {
    lookups.push(where.email);
    return matching(where)[0] ?? null;
  };
  db.license.findMany = async ({ where, orderBy, take }: any) => {
    lookups.push(where.email);
    assert.deepEqual(orderBy[0], { lastEmailSentAt: { sort: 'asc', nulls: 'first' } });
    return matching(where)
      .sort((a, b) => Number(a.lastEmailSentAt ?? 0) - Number(b.lastEmailSentAt ?? 0))
      .slice(0, take);
  };
  db.license.updateMany = async ({ where, data }: any) => {
    const row = rows.find(candidate => candidate.id === where.id)!;
    const cutoff = where.OR[1].lastEmailSentAt.lt;
    if (row.lastEmailSentAt && !(row.lastEmailSentAt < cutoff)) return { count: 0 };
    Object.assign(row, data);
    return { count: 1 };
  };
  db.license.update = async ({ where, data }: any) =>
    Object.assign(rows.find(row => row.id === where.id)!, data);
  db.licenseEvent.count = async ({ where }: any) => events.filter(event =>
    event.licenseId === where.licenseId && event.type === where.type && event.createdAt >= where.createdAt.gte).length;
  db.licenseEvent.create = async ({ data }: any) => {
    events.push({ ...data, metadata: JSON.parse(data.metadata), createdAt: new Date() });
    return data;
  };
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

const retrieve = () => POST(post('/api/licenses/retrieve', { email: 'buyer@example.com' }));
const sentKeys = () => bodies.map(body => /KEY-\w+/.exec(body)![0]).sort();

test('retrieval sends every usable license, not dead ones', async () => {
  rows = [
    { id: 'older', status: 'ACTIVE', createdAt: 1 },
    { id: 'usable', status: 'ACTIVE', createdAt: 2 },
    { id: 'lapsed', status: 'ACTIVE', expiresAt: new Date(0), createdAt: 3 },
    { id: 'refunded', status: 'CANCELED', createdAt: 4 },
  ];

  assert.equal((await retrieve()).status, 200);
  assert.deepEqual(sentKeys(), ['KEY-older', 'KEY-usable']);
});

test('more than 5 licenses arrive over two requests', async () => {
  rows = Array.from({ length: 7 }, (_, i) => ({ id: `n${i}`, status: 'ACTIVE', createdAt: i }));
  await retrieve();
  assert.equal(bodies.length, 5);
  await retrieve();
  assert.deepEqual(sentKeys(), rows.map(row => `KEY-${row.id}`));
});

test('a license is resent at most 3 times in 24 hours, whatever the IP, with the same answer', async (t) => {
  t.mock.timers.enable({ apis: ['Date'], now: Date.now() });
  const answers: unknown[] = [];
  for (let i = 0; i < 5; i++) {
    const response = await retrieve();
    answers.push([response.status, await response.json()]);
    t.mock.timers.tick(2 * 60 * 1000);
  }
  assert.equal(sentTo.length, 3);
  for (const answer of answers) assert.deepEqual(answer, answers[0]);

  t.mock.timers.tick(24 * 60 * 60 * 1000);
  await retrieve();
  assert.equal(sentTo.length, 4);
});

test('simultaneous requests send a license once', async () => {
  const responses = await Promise.all(Array.from({ length: 10 }, retrieve));
  assert.deepEqual(new Set(responses.map(response => response.status)), new Set([200]));
  assert.equal(sentTo.length, 1);
});

test('a failed send records a readable reason and does not use up a resend', async (t) => {
  const logged: string[] = [];
  t.mock.method(console, 'error', (line: string) => logged.push(line));
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const works = globalThis.fetch;
  globalThis.fetch = async () => Response.json(
    { statusCode: 429, name: 'daily_quota_exceeded', message: 'Quota reached for buyer@example.com' }, { status: 429 });
  let done = false;
  const pending = retrieve().finally(() => { done = true; });
  while (!done) {
    await new Promise(resolve => setImmediate(resolve));
    t.mock.timers.tick(1000);
  }
  assert.equal((await pending).status, 200);
  assert.deepEqual(events.map(event => [event.type, event.metadata.error]),
    [['email_failed', 'daily_quota_exceeded: Quota reached for <email>']]);
  assert.match(logged.join('\n'), /daily_quota_exceeded: Quota reached for <email>/);
  assert.doesNotMatch(logged.join('\n'), /object Object|buyer@/);

  t.mock.timers.reset();
  globalThis.fetch = works;
  await retrieve();
  assert.equal(sentTo.length, 1);
});

test('error descriptions never contain keys or addresses', (t) => {
  const uuid = '01234567-89ab-cdef-0123-456789abcdef';
  const error = new TypeError(`no VL-AB_DEF-123456-X-YZ_9 or ${uuid} for Pat.O'Brien@example.com with re_12345678abc`);
  assert.equal(describeError(error), 'TypeError: no <key> or <key> for <email> with <key>');
  assert.equal(describeError({ statusCode: 500 }), 'Unknown error (fields: statusCode)');
  assert.equal(describeError(undefined), 'undefined');
  const write = t.mock.method(console, 'error', () => {});
  logger.error('failed', error, { cause: error });
  assert.doesNotMatch(String(write.mock.calls[0].arguments[0]), /VL-|Brien|re_1|0123/);
});

test('admin lookup prefers a usable license over a newer dead one, but still finds dead ones', async () => {
  const find = async () => (await (await getLicense(post('/api/admin/get-license', { email: 'buyer@example.com' }))).json()).license.id;
  rows = [{ id: 'usable', status: 'ACTIVE', createdAt: 1 }, { id: 'refunded', status: 'CANCELED', createdAt: 2 }];
  assert.equal(await find(), 'usable');
  rows.shift();
  assert.equal(await find(), 'refunded');
});

test('retrieval answers the same with a usable license, only dead ones, or none', async () => {
  const answers: unknown[] = [];
  for (const candidates of [
    [{ id: 'usable', status: 'ACTIVE', createdAt: 1 }],
    [{ id: 'refunded', status: 'CANCELED', createdAt: 1 }, { id: 'ended', status: 'EXPIRED', createdAt: 2 }],
    [],
  ]) {
    rows = candidates;
    const response = await retrieve();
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
