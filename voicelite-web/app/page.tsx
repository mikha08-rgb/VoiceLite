import { Shell, SUPPORT_EMAIL } from '@/components/site';
import { Demo } from '@/components/demo';
import { BuyButton } from '@/components/buy-button';
import { InstallHelpLink } from '@/components/install-help-link';
import { CURRENT_VERSION } from '@/lib/version';

// Every claim here was checked against the desktop app's code (2026-12). Check again before adding one.
const DOWNLOAD = `/api/download?version=${CURRENT_VERSION}`;

const QUESTIONS: { q: string; a: string; id?: string }[] = [
  { q: 'Does it need the internet?', a: 'Once, to download the speech model (about 490 MB) the first time you open it. After that you can dictate offline. It checks for updates when it starts and once a day after that, which you can turn off. Pro goes online once per PC to activate your license, and once more if you want translation (about 154 MB).' },
  { q: 'What do I get with Pro?', a: 'Two things: your own list of words and how you want them written, and Spanish, French or German speech turned into English text. Dictation itself is the same in both, with the same accuracy.' },
  { q: 'Do I need a powerful computer?', a: 'No. It runs on the processor, so you don\'t need a graphics card. You need 64-bit Windows 10 or 11, 8 GB of memory, and about 2 GB of free disk space to set it up.' },
  { q: 'Which languages does it work in?', a: 'It uses NVIDIA\'s Parakeet v3 speech model, which recognizes 25 European languages, including English, Spanish, French and German. You don\'t have to pick one. The app itself is in English.' },
  { q: 'Does it work in every app?', a: 'In most of them. Programs running as administrator don\'t accept text from VoiceLite unless you run VoiceLite as administrator too.' },
  { q: 'How long can I talk?', a: 'Up to five minutes at a time, whether you press to start and stop or hold the key. If you hit the limit, it stops and types what you\'ve said so far. Dictations of a minute or two come out more accurate than very long ones.' },
  { id: 'install', q: 'Why does Windows warn me when I install it?', a: 'The installer isn\'t signed with a paid certificate, so Windows doesn\'t recognize it. If your browser holds the download, open its downloads list and choose Keep. If you see "Windows protected your PC", choose More info, then Run anyway. The source code is on GitHub if you\'d like to check it first.' },
  { q: 'Is there a Mac version?', a: 'Not yet. VoiceLite is for Windows.' },
  { q: 'Can I get a refund?', a: `Yes. Email ${SUPPORT_EMAIL} within 30 days of buying and you'll get your money back.` },
];

const jsonLd = [
  {
    '@context': 'https://schema.org',
    '@type': 'SoftwareApplication',
    name: 'VoiceLite',
    description: 'Dictation for Windows. Press a hotkey, talk, and the text is typed at your cursor. Speech recognition runs on your own PC.',
    operatingSystem: 'Windows 10, Windows 11',
    applicationCategory: 'ProductivityApplication',
    downloadUrl: 'https://voicelite.app/api/download',
    softwareVersion: CURRENT_VERSION,
    offers: [
      { '@type': 'Offer', name: 'VoiceLite Free', price: '0', priceCurrency: 'USD' },
      { '@type': 'Offer', name: 'VoiceLite Pro', price: '20', priceCurrency: 'USD' },
    ],
  },
  {
    '@context': 'https://schema.org',
    '@type': 'FAQPage',
    mainEntity: QUESTIONS.map(({ q, a }) => ({ '@type': 'Question', name: q, acceptedAnswer: { '@type': 'Answer', text: a } })),
  },
];

export default function HomePage() {
  return (
    <Shell nav={<><a href="#private">Privacy</a><a href="#pricing">Pricing</a><a href="#faq">Questions</a><a className="btn" href={DOWNLOAD}>Download</a></>}>
      <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: JSON.stringify(jsonLd) }} />

      <header className="hero">
        <h1>The fastest way to type is to talk.</h1>
        <p className="sub">Press a key and talk. VoiceLite types what you said into whatever app you&apos;re in.</p>
        <a className="btn" href={DOWNLOAD}>Download for Windows</a>
        <p className="fine phone">On your phone? Open voicelite.app on your Windows PC to install it.</p>
        <p className="fine"><InstallHelpLink /></p>
        <p className="fine"><span>Free to use.</span> <span>No account.</span> <span>Windows 10 and 11.</span> <span>82 MB, then a one-time</span> <span>490 MB download</span> when you first open it.</p>
        <Demo />
      </header>

      <section className="row" id="features">
        <div>
          <h2>Works in the apps you already use</h2>
          <p>VoiceLite puts the text wherever your cursor is. There&apos;s nothing to connect and nothing to set up for each app.</p>
        </div>
        <div className="art" aria-hidden="true">
          <div className="fields">
            <div><b>Slack</b>Running ten minutes late, start without me.</div>
            <div><b>Excel</b>Invoice sent, waiting on payment.</div>
            <div><b>ChatGPT</b>Plan three days in Lisbon in May. We like walking and we don&apos;t like museums.</div>
            <div><b>VS Code</b>Retry once before showing the error.<i className="caret" /></div>
          </div>
        </div>
      </section>

      <section className="say" id="private">
        <h2>Your voice stays on your computer</h2>
        <p>Many dictation apps send your audio to their servers. VoiceLite does the speech recognition on your own PC, so it needs no account and it still works with the internet off.</p>
      </section>

      <section className="row">
        <div>
          <h2>About four times faster than typing</h2>
          <p>Most people type around 40 words a minute and talk at around 150. A hundred-word email takes two and a half minutes to type and 40 seconds to say.</p>
        </div>
        <div className="art speed" aria-hidden="true">
          <div><div className="n">Typing 100 words<b>2:30</b></div><div className="t" /></div>
          <div><div className="n">Saying 100 words<b>0:40</b></div><div className="t v" style={{ width: '26.7%' }} /></div>
        </div>
      </section>

      <section className="center">
        <h2>A few details</h2>
        <ul className="bits">
          <li><b>Press or hold</b><span>Tap the hotkey to start and stop, or hold it while you talk. You can change the keys.</span></li>
          <li><b>Shows it&apos;s listening</b><span>A small pill at the bottom of the screen moves with your voice.</span></li>
          <li><b>Text shortcuts</b><span>Say a short phrase and get a longer one, like your address.</span></li>
          <li><b>Keeps a week of history</b><span>Copy or reuse something you dictated earlier, up to 250 items. It&apos;s stored on your PC.</span></li>
        </ul>
      </section>

      <section className="center" id="pricing">
        <h2>Pricing</h2>
        <div className="plans">
          <div className="plan">
            <h3>Free</h3>
            <div className="amt">$0</div>
            <p className="once">No trial and no usage limit</p>
            <ul>
              <li>Dictation in your Windows apps</li>
              <li>The same accuracy as Pro</li>
              <li>Text shortcuts and history</li>
            </ul>
            <a className="btn line" href={DOWNLOAD}>Download for Windows</a>
            <p className="fine">82 MB, then a 490 MB speech model.</p>
          </div>
          <div className="plan">
            <h3>Pro</h3>
            <div className="amt">$20</div>
            <p className="once">One-time purchase, for up to 3 PCs</p>
            <ul>
              <li>Everything in Free</li>
              <li>Your own dictionary<span>Names and unusual words, written your way.</span></li>
              <li>Translate to English<span>Speak Spanish, French or German and get English text.</span></li>
            </ul>
            <BuyButton />
          </div>
        </div>
      </section>

      <section className="center" id="faq">
        <h2>Questions</h2>
        <div className="faq">
          {QUESTIONS.map(({ id, q, a }) => <details key={q} id={id}><summary>{q}</summary><p>{a}</p></details>)}
        </div>
      </section>
    </Shell>
  );
}
