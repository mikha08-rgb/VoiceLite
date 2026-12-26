'use client';

import { useEffect, useRef } from 'react';
import { Icon } from './site';

const APPS = [
  { title: 'New message', text: "Hi Dana, Thursday at two works for me. I'll bring the printed drafts so we can mark them up together." },
  { title: 'Studio', text: "Notes are nearly done. I'll post them in an hour and we can ship Friday morning." },
  { title: 'Trip notes', text: 'The hotel is ten minutes from the station, so we can walk. Still need to book the museum for Saturday.' },
];
const WORD_MS = 165;

/** A drawing of the app at work: press, talk, press again, the text lands. Plays each example once, then stops on the last. */
export function Demo() {
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const el = root.current!;
    const $ = (s: string) => el.querySelector<HTMLElement>(s)!;
    const $$ = (s: string) => Array.from(el.querySelectorAll<HTMLElement>(s));
    const pill = $('.pill'), bars = $$('.pill .bars i'), title = $('.ttl'), said = $('.said'), keys = $('.keys');
    const steps = $$('.steps li'), panes = $$('.app');
    const timers = new Set<ReturnType<typeof setTimeout>>();
    let level: ReturnType<typeof setInterval> | undefined;
    let n = 0;

    const after = (ms: number, run: () => void) => {
      const t = setTimeout(() => { timers.delete(t); run(); }, ms);
      timers.add(t);
    };
    const step = (i: number) => steps.forEach((s, k) => s.classList.toggle('now', k === i));
    const press = () => { keys.classList.add('down'); after(190, () => keys.classList.remove('down')); };
    const speak = (text: string) => {
      said.textContent = '';
      return text.split(' ').map((word) => {
        const i = document.createElement('i');
        i.textContent = word;
        said.append(i, ' ');
        return i;
      });
    };

    if (matchMedia('(prefers-reduced-motion: reduce)').matches) {
      speak(APPS[0].text).forEach((w) => w.classList.add('on'));
      panes[0].querySelector('.out')!.textContent = APPS[0].text;
      step(2);
      return;
    }

    const cycle = () => {
      const at = n, { text } = APPS[at];
      const out = panes[at].querySelector<HTMLElement>('.out')!;
      panes.forEach((p, k) => p.classList.toggle('on', k === at));
      title.textContent = APPS[at].title;
      out.textContent = '';
      step(-1);
      const words = speak(text);
      after(600, () => {
        step(0); press();
        pill.classList.remove('busy'); pill.classList.add('on');
        level = setInterval(() => bars.forEach((b, i) => {
          const mid = 1 - Math.abs(i - 4) / 6;
          b.style.height = `${4 + Math.random() * 22 * mid}px`;
        }), 85);
        after(450, () => {
          step(1);
          words.forEach((w, i) => after(i * WORD_MS, () => w.classList.add('on')));
        });
        after(450 + words.length * WORD_MS + 350, () => {
          clearInterval(level);
          bars.forEach((b) => { b.style.height = ''; });
          pill.classList.add('busy'); step(2); press();
          after(420, () => {
            pill.classList.remove('on');
            out.textContent = text; out.classList.add('fresh');
            requestAnimationFrame(() => requestAnimationFrame(() => out.classList.remove('fresh')));
            if (++n < APPS.length) after(4200, cycle);
          });
        });
      });
    };
    cycle();
    return () => { timers.forEach(clearTimeout); clearInterval(level); };
  }, []);

  const text = <><span className="out" /><i className="caret" /></>;
  return (
    <div ref={root}>
      <div className="scene" role="img" aria-label="VoiceLite typing a dictated message into an email, a chat and a document">
        <div className="win back">{[40, 64, 52, 70, 36].map((w) => <i key={w} style={{ width: `${w}%` }} />)}</div>
        <div className="win back2">{[52, 74, 60, 44].map((w) => <i key={w} style={{ width: `${w}%` }} />)}</div>
        <div className="win">
          <div className="bar"><span className="d"><i /><i /><i /></span><span className="ttl">New message</span></div>
          <div className="app mail on">
            <div className="f">To <em>Dana Whitfield</em></div>
            <div className="f">Subject <b>Thursday</b></div>
            <div className="body">{text}</div>
            <div className="acts"><span className="send">Send</span><b>B</b><i style={{ fontFamily: 'Georgia,serif' }}>I</i><u>U</u></div>
          </div>
          <div className="app chat">
            <div className="side"><b>Studio</b><span>general</span><span className="cur">launch</span><span>design</span><span>random</span></div>
            <div className="main">
              <div className="msgs">
                <div className="m"><u style={{ background: '#8B8E95' }}>S</u><div><b>Sam</b>Are we still shipping the update on Friday?</div></div>
                <div className="m"><u style={{ background: '#4B4E55' }}>P</u><div><b>Priya</b>The installer&apos;s done. Just waiting on the release notes.</div></div>
              </div>
              <div className="box">{text}</div>
            </div>
          </div>
          <div className="app doc">
            <div className="sheet">
              <h5>Trip notes</h5>
              <p>Flights are booked for the ninth, landing just after noon.</p>
              <p>{text}</p>
            </div>
          </div>
        </div>
        <span className="pill"><span className="dot" /><span className="bars">{Array.from({ length: 9 }, (_, i) => <i key={i} />)}</span></span>
        <div className="task"><i /><i /><i /><i /><i /><div className="tray"><Icon size="t" /><span>10:42</span></div></div>
      </div>
      <ol className="steps">
        <li><b>Press your hotkey</b><div className="keys"><kbd>Ctrl</kbd><kbd>Alt</kbd><kbd>Space</kbd></div></li>
        <li><b>Talk</b><div className="said" aria-hidden="true" /></li>
        <li><b>Press again to type it</b><div className="res">The text lands at your cursor, all at once.</div></li>
      </ol>
    </div>
  );
}
