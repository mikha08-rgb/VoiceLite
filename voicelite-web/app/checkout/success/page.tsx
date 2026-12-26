import type { Metadata } from 'next';
import Link from 'next/link';
import { Shell, SUPPORT_EMAIL } from '@/components/site';
import { CURRENT_VERSION } from '@/lib/version';

export const metadata: Metadata = { title: 'Thank you - VoiceLite', robots: { index: false } };

export default async function CheckoutSuccessPage({ searchParams }: { searchParams: Promise<{ session_id?: string | string[] }> }) {
  const { session_id } = await searchParams;
  const order = Array.isArray(session_id) ? session_id[0] : session_id;
  return (
    <Shell>
      <section className="card">
        <h1>Thanks for buying VoiceLite Pro</h1>
        <p>Your license key and receipt are on their way to the email you used at checkout.</p>
        <ol>
          <li><span>Find the email with your key and receipt. It usually arrives in a minute or two.</span></li>
          <li><span>Open VoiceLite. If you don&apos;t have it yet, download it below.</span></li>
          <li><span>Go to Settings, then Account, paste your key and click Activate.</span></li>
          <li><span>Your word list is in Settings, under Dictionary. For translation, go to Settings, then Transcription, turn on Translate my speech to English, pick your language, click Install translation model (about 154 MB), then click Save.</span></li>
        </ol>
        <div className="acts">
          <a className="btn" href={`/api/download?version=${CURRENT_VERSION}`}>Download for Windows</a>
          <Link className="btn line" href="/">Back to the home page</Link>
        </div>
        <p>No email? Check your spam folder, or <Link href="/retrieve">have the key sent again</Link>. If you typed the wrong email at checkout, or need anything else, write to <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>{order ? ' and include the order number below' : ''}.</p>
        {order && <p className="small">Order {order}</p>}
      </section>
    </Shell>
  );
}
