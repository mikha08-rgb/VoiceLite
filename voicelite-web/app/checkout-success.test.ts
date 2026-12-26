import assert from 'node:assert/strict';
import test from 'node:test';
import { renderToStaticMarkup } from 'react-dom/server';

test('the thank you page mentions the receipt and says what to do after a mistyped email', async () => {
  // Only the Next.js build understands these two imports of the page shell.
  require.extensions['.css'] = () => {};
  require('next/font/google').Instrument_Sans = () => ({});
  const { default: CheckoutSuccessPage } = await import('./checkout/success/page');
  const render = async (query: { session_id?: string }) =>
    renderToStaticMarkup(await CheckoutSuccessPage({ searchParams: Promise.resolve(query) }));

  const html = await render({ session_id: 'cs_test_1' });
  assert.ok(html.includes('Your license key and receipt are on their way'));
  assert.ok(html.includes('wrong email at checkout'));
  assert.ok(html.includes('include the order number below'));
  assert.ok(html.includes('Order cs_test_1'));
  assert.ok(!(await render({})).includes('order number'));
});
