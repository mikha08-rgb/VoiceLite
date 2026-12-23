import type { Metadata } from 'next';
import Link from 'next/link';
import { Shell, SUPPORT_EMAIL } from '@/components/site';

export const metadata: Metadata = { title: 'Checkout cancelled - VoiceLite', robots: { index: false } };

export default function CheckoutCancelPage() {
  return (
    <Shell>
      <section className="card">
        <h1>Checkout cancelled</h1>
        <p>You haven&apos;t been charged. If something went wrong, write to <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>.</p>
        <div className="acts">
          <Link className="btn" href="/#pricing">Back to pricing</Link>
        </div>
      </section>
    </Shell>
  );
}
