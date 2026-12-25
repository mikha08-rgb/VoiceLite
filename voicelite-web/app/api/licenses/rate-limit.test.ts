import assert from 'node:assert/strict';
import test from 'node:test';
import { NextRequest } from 'next/server';
import { prisma } from '@/lib/prisma';

type Handler = (request: NextRequest) => Promise<Response>;
const handlers: Record<string, Handler> = {};
let limits: typeof import('@/lib/ratelimit');

test.before(async () => {
  // The routes only rate limit when Upstash is configured, which is read on import.
  // Every limiter is replaced below, so nothing contacts this address.
  process.env.UPSTASH_REDIS_REST_URL = 'https://upstash.invalid';
  process.env.UPSTASH_REDIS_REST_TOKEN = 'test';
  limits = await import('@/lib/ratelimit');
  handlers.validate = (await import('./validate/route')).POST;
  handlers.deactivate = (await import('./deactivate/route')).POST;
});

for (const route of ['validate', 'deactivate']) {
  for (const [blocked, expected, status] of [
    ['ip', ['ip:10.0.0.1'], 429],
    ['key', ['ip:10.0.0.1', 'key:VL-AAAAAA-BBBBBB-CCCCCC'], 429],
    ['nothing', ['ip:10.0.0.1', 'key:VL-AAAAAA-BBBBBB-CCCCCC'], 200],
  ] as const) {
    test(`${route} with ${blocked} blocked uses up only ${expected.length} limit(s)`, async () => {
      const used: string[] = [];
      for (const [name, limiter] of [
        ['ip', limits.licenseValidationIpRateLimit],
        ['key', limits.licenseValidationKeyRateLimit],
      ] as const) {
        (limiter as any).limit = async (identifier: string) => {
          used.push(`${name}:${identifier}`);
          return { success: name !== blocked, limit: 1, remaining: 0, reset: Date.now() };
        };
      }
      let lookups = 0;
      (prisma as any).license.findUnique = async () => { lookups++; return null; };

      const response = await handlers[route](new NextRequest(`http://localhost/api/licenses/${route}`, {
        method: 'POST',
        body: JSON.stringify({ licenseKey: 'VL-AAAAAA-BBBBBB-CCCCCC', machineId: 'machine-0001' }),
        headers: { 'x-real-ip': '10.0.0.1' },
      }));

      assert.equal(response.status, status);
      assert.deepEqual(used, expected);
      assert.equal(lookups, status === 200 ? 1 : 0);
    });
  }

  test(`${route}: made-up keys from many addresses do not block a customer`, async () => {
    // Counts like the real limiters, through every limiter the module has.
    for (const [name, limiter] of Object.entries(limits)) {
      if (!name.startsWith('licenseValidation')) continue;
      const max = name.includes('Global') ? 1000 : 30;
      const counts = new Map<string, number>();
      (limiter as any).limit = async (identifier: string) => {
        const count = (counts.get(identifier) ?? 0) + 1;
        counts.set(identifier, count);
        return { success: count <= max, limit: max, remaining: 0, reset: Date.now() };
      };
    }
    (prisma as any).license.findUnique = async () => null;
    const send = (ip: string, licenseKey: string) => handlers[route](new NextRequest(`http://localhost/api/licenses/${route}`, {
      method: 'POST',
      body: JSON.stringify({ licenseKey, machineId: 'machine-0001' }),
      headers: { 'x-real-ip': ip },
    }));

    for (let i = 0; i < 40 * 30; i++) {
      await send(`10.1.0.${i % 40}`, `VL-FAKEXX-FAKEXX-${String(i).padStart(6, '0')}`);
    }
    assert.equal((await send('10.1.0.0', 'VL-FAKEXX-FAKEXX-999999')).status, 429);
    assert.equal((await send('10.2.0.1', 'VL-AAAAAA-BBBBBB-CCCCCC')).status, 200);
  });
}

test('a failing Redis does not put the license key in the log', async (t) => {
  const { checkRateLimit } = await import('@/lib/ratelimit');
  const logged = t.mock.method(console, 'error', () => {});
  const key = 'VL-ABCDEF-GHJKLM-NPQRST';
  const broken = {
    limit: async () => {
      throw new Error(`max requests limit exceeded, command was: ["evalsha","${key}","203.0.113.7"]`);
    },
  };
  await checkRateLimit(key, broken as never);
  const text = JSON.stringify(logged.mock.calls.map((call) => call.arguments));
  assert.match(text, /max requests limit exceeded/);
  assert.doesNotMatch(text, /VL-|203\.0\.113/);
});
