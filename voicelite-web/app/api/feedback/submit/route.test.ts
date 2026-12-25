import assert from 'node:assert/strict';
import test from 'node:test';
import { NextRequest } from 'next/server';
import { prisma } from '@/lib/prisma';
import { POST } from './route';

async function submit(email: unknown) {
  const saved: unknown[] = [];
  (prisma as any).feedback.create = async ({ data }: any) => {
    saved.push(data.email);
    return { id: 'feedback_1' };
  };
  const response = await POST(new NextRequest('http://localhost/api/feedback/submit', {
    method: 'POST',
    body: JSON.stringify({ type: 'GENERAL', subject: 'Subject', message: 'A long enough message', email }),
  }));
  return { status: response.status, saved };
}

test.before(() => {
  // Without these the route skips its rate limiter, so nothing contacts Upstash.
  delete process.env.UPSTASH_REDIS_REST_URL;
  delete process.env.UPSTASH_REDIS_REST_TOKEN;
});

for (const [email, saved] of [
  ['José@example.com', 'José@example.com'],
  ['info@bücher.example', 'info@xn--bcher-kva.example'],
  [' buyer@example.com ', 'buyer@example.com'],
  ['', null],
  [undefined, null],
]) {
  test(`feedback accepts the email ${JSON.stringify(email)}`, async () => {
    assert.deepEqual(await submit(email), { status: 201, saved: [saved] });
  });
}

test('feedback still rejects unusable emails', async () => {
  for (const email of ['nope', 'a b@example.com', 'buyer@example.com\nbcc@example.com', 42]) {
    assert.deepEqual(await submit(email), { status: 400, saved: [] });
  }
});
