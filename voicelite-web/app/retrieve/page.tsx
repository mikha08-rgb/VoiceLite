'use client';

import { useState } from 'react';
import { Shell, SUPPORT_EMAIL } from '@/components/site';

export default function RetrieveLicensePage() {
  const [email, setEmail] = useState('');
  const [status, setStatus] = useState<'idle' | 'loading' | 'success' | 'error'>('idle');
  const [message, setMessage] = useState('');

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setStatus('loading');
    setMessage('');

    try {
      const response = await fetch('/api/licenses/retrieve', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email }),
      });

      // Checked before the body is read: the host can answer 429 without JSON.
      if (response.status === 429) {
        setStatus('error');
        setMessage('Too many tries. Please wait an hour, then try again.');
        return;
      }

      const data = await response.json();

      if (response.ok) {
        setStatus('success');
        setMessage(data.message || 'If a license exists for this email, you will receive it shortly.');
      } else {
        setStatus('error');
        setMessage(data.error || 'Something went wrong. Please try again.');
      }
    } catch (err) {
      setStatus('error');
      setMessage('Unable to connect. Please try again.');
    }
  };

  return (
    <Shell>
      <section className="card">
        {status === 'success' ? (
          <div role="status">
            <h1>Check your email</h1>
            <p>{message}</p>
            <p>It can take a couple of minutes. Look in your spam folder too.</p>
            <div className="acts">
              <button className="btn line" onClick={() => { setStatus('idle'); setEmail(''); }}>Try a different email</button>
            </div>
          </div>
        ) : (
          // noValidate: browsers reject accented letters before the "@"; the API validates.
          <form onSubmit={handleSubmit} noValidate>
            <h1>Lost your license?</h1>
            <p>Enter the email you used to buy VoiceLite Pro and we&apos;ll send your key again.</p>
            <label htmlFor="email">Email</label>
            <input type="email" id="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)}
              placeholder="you@example.com" required disabled={status === 'loading'} />
            {status === 'error' && <p className="err" role="alert" style={{ marginTop: 12 }}>{message}</p>}
            <div className="acts">
              <button type="submit" className="btn" disabled={status === 'loading' || !email}>
                {status === 'loading' ? 'Sending' : 'Send my license key'}
              </button>
            </div>
          </form>
        )}
        <p>Need help? Write to <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>.</p>
      </section>
    </Shell>
  );
}
