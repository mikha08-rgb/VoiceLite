import Link from 'next/link';
import { Instrument_Sans } from 'next/font/google';
import '@/app/site.css';

const instrument = Instrument_Sans({ subsets: ['latin'], variable: '--font-instrument' });

export const SUPPORT_EMAIL = 'basementhustlellc@gmail.com';

const LEVELS = ['40%', '80%', '100%', '60%', '40%'];

export function Icon({ size }: { size: 's' | 't' }) {
  return (
    <span className={`icon ${size}`} aria-hidden="true">
      <b />
      <span>{LEVELS.map((height, i) => <i key={i} style={{ height }} />)}</span>
    </span>
  );
}

export function Shell({ nav, children }: { nav?: React.ReactNode; children: React.ReactNode }) {
  return (
    <div className={`vl ${instrument.variable}`}>
      <div className="top">
        <nav className="nav wrap">
          <Link className="mark" href="/"><Icon size="s" />VoiceLite</Link>
          {nav && <div className="nav-links">{nav}</div>}
        </nav>
      </div>
      <main className="wrap">
        {children}
        <footer className="foot">
          <span>© {new Date().getFullYear()} VoiceLite</span><span className="gap" />
          <Link href="/privacy">Privacy</Link>
          <Link href="/terms">Terms</Link>
          <Link href="/retrieve">Lost your license?</Link>
          <Link href="/feedback">Feedback</Link>
          <a href="https://github.com/mikha08-rgb/VoiceLite">GitHub</a>
          <a href={`mailto:${SUPPORT_EMAIL}`}>Contact</a>
        </footer>
      </main>
    </div>
  );
}
