import assert from 'node:assert/strict';
import test from 'node:test';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SearchParamsContext } from 'next/dist/shared/lib/hooks-client-context.shared-runtime';

// Only the Next.js build understands these imports.
require.extensions['.css'] = () => {};
Object.assign(require('next/font/google'), { Instrument_Sans: () => ({}), Geist: () => ({}), Geist_Mono: () => ({}) });

test('a shared link previews the page it points to, not the home page', async () => {
  const { metadata } = await import('./layout');
  // Next.js copies each page's own title and description into the preview only where the layout sets none.
  for (const preview of [metadata.openGraph, metadata.twitter]) {
    assert.ok(preview && !('title' in preview) && !('description' in preview));
  }
  assert.equal(metadata.openGraph?.url, './');
  assert.ok(metadata.title && metadata.description);
  const { metadata: feedback } = await import('./feedback/page');
  assert.ok(feedback.description);
});

test('screen readers hear which feedback type is chosen', async () => {
  const { default: FeedbackForm } = await import('./feedback/feedback-form-client');
  const html = renderToStaticMarkup(createElement(SearchParamsContext.Provider, { value: new URLSearchParams() }, createElement(FeedbackForm)));
  assert.equal(html.match(/aria-pressed="true"/g)?.length, 1);
  assert.equal(html.match(/aria-pressed="false"/g)?.length, 3);
  assert.match(html, /role="group" aria-labelledby="feedback-type"/);
});

test('the home page says that programs running as administrator are an exception', async () => {
  const { default: HomePage } = await import('./page');
  assert.match(renderToStaticMarkup(createElement(HomePage)), /<summary>Does it work in every app\?<\/summary><p>[^<]*administrator/);
});
