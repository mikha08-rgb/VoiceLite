import assert from 'node:assert/strict';
import test from 'node:test';
import { sendLicenseEmail } from '../lib/emails/license-email';
import { CURRENT_VERSION } from '../lib/version';

test('the license email sends buyers to the installer, in both the HTML and the plain text', async (t) => {
  process.env.RESEND_API_KEY = 're_test';
  process.env.RESEND_FROM_EMAIL = 'VoiceLite <test@example.com>';
  t.after(() => { delete process.env.RESEND_API_KEY; delete process.env.RESEND_FROM_EMAIL; });
  const sent: { html: string; text: string }[] = [];
  t.mock.method(globalThis, 'fetch', async (_url: unknown, init: RequestInit) => {
    sent.push(JSON.parse(String(init.body)));
    return Response.json({ id: 'email_test' });
  });

  assert.equal((await sendLicenseEmail({ email: 'buyer@example.com', licenseKey: 'VL-TEST' })).success, true);

  const url = `https://voicelite.app/api/download?version=${CURRENT_VERSION}`;
  assert.equal(sent.length, 1);
  assert.ok(sent[0].html.includes(`href="${url}"`));
  assert.ok(sent[0].text.split('\n').includes(url));
  for (const body of [sent[0].html, sent[0].text]) {
    assert.ok(body.includes('VL-TEST'));
    assert.ok(!body.includes('releases/latest'));
    assert.ok(!/receipt/i.test(body)); // a key sent again later is not a purchase
  }
});
