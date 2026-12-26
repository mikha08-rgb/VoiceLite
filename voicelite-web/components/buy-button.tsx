'use client';

import { useEffect, useState } from 'react';
import { SUPPORT_EMAIL } from './site';

export function BuyButton() {
  const [state, setState] = useState<'idle' | 'loading' | 'failed'>('idle');

  // Back from Stripe can restore this page from the back/forward cache with its old state.
  useEffect(() => {
    const onPageShow = (event: PageTransitionEvent) => {
      if (event.persisted) setState('idle');
    };
    window.addEventListener('pageshow', onPageShow);
    return () => window.removeEventListener('pageshow', onPageShow);
  }, []);

  const buy = async () => {
    setState('loading');
    try {
      const response = await fetch('/api/checkout', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
      });
      if (!response.ok) throw new Error('Failed to create checkout session');
      const data = await response.json();
      if (!data.url) throw new Error('Checkout session missing redirect URL');
      window.location.href = data.url;
    } catch (error) {
      console.error('Checkout error:', error);
      setState('failed');
    }
  };

  return (
    <>
      <button className="btn" onClick={buy} disabled={state === 'loading'}>
        {state === 'loading' ? 'Opening checkout' : 'Buy Pro for $20'}
      </button>
      {state === 'failed' ? (
        <p className="fine err" role="alert">Checkout didn&apos;t open. Nothing was charged. Try again in a few minutes, or write to <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>.</p>
      ) : (
        <p className="fine">Paid through Stripe. 30-day refund.</p>
      )}
    </>
  );
}
