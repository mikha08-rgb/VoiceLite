import assert from 'node:assert/strict';
import test from 'node:test';
import nextConfig from '../next.config';

test('every path gets the basic security headers and no script-restricting policy', async () => {
  const rules = await nextConfig.headers!();
  assert.deepEqual(rules.map(rule => rule.source), ['/:path*']);
  assert.deepEqual(Object.fromEntries(rules[0].headers.map(({ key, value }) => [key, value])), {
    'X-Content-Type-Options': 'nosniff',
    'Referrer-Policy': 'strict-origin-when-cross-origin',
    'X-Frame-Options': 'DENY',
    'Content-Security-Policy': "frame-ancestors 'none'",
  });
});
