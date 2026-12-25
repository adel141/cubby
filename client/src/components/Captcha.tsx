import { useEffect, useRef, useState } from 'react';
import type { CaptchaPurpose, Challenge } from '../../../core/types';
import { api } from '../api';
import type { CaptchaAnswer } from '../api/types';
import { solve } from '../robotCheck';
import { errorText } from '../state/load';
import { Problem } from './Pieces';

// "I am not a robot". The shop's own check makes a bot do some work for each try; it does not prove that someone is
// human. When the server has Turnstile keys, Cloudflare's check shows instead (not yet tried with real keys).
// An answer works once, so give this a new key after each try.

interface Turnstile {
  render(element: HTMLElement, options: Record<string, unknown>): string;
  remove(id: string): void;
}

let turnstileScript: Promise<Turnstile> | undefined;

function loadTurnstile() {
  turnstileScript ??= new Promise((resolve, reject) => {
    const script = document.createElement('script');
    script.src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
    script.onload = () => resolve((window as unknown as { turnstile: Turnstile }).turnstile);
    script.onerror = () => {
      turnstileScript = undefined;
      script.remove();
      reject(new Error('The robot check did not load. Check your connection, then reload the page.'));
    };
    document.head.append(script);
  });
  return turnstileScript;
}

/** The server keeps puzzles for five minutes. A tick uses the first ones only while they are fresh. */
const FRESH_MS = 4 * 60_000;
/** An answer is cleared a little before the server would refuse it. */
const ANSWER_LASTS_MS = 270_000;

export function Captcha({ purpose, onAnswer }: { purpose: CaptchaPurpose; onAnswer: (answer: CaptchaAnswer) => void }) {
  const [kind, setKind] = useState<Challenge['kind']>('box');
  const [progress, setProgress] = useState<number | null>(null);
  const [done, setDone] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const holder = useRef<HTMLDivElement>(null);
  const first = useRef<{ challenge: Challenge; at: number } | null>(null);
  const expiry = useRef(0);
  const answer = useRef(onAnswer);
  useEffect(() => {
    answer.current = onAnswer;
  });

  useEffect(() => {
    let current = true;
    let stop = () => {};
    answer.current(null);
    (async () => {
      const challenge = await api.captcha(purpose);
      if (!current) return;
      if (challenge.kind === 'box') {
        first.current = { challenge, at: performance.now() };
        return;
      }
      setKind('turnstile');
      const turnstile = await loadTurnstile();
      if (!current || !holder.current) return;
      const id = turnstile.render(holder.current, {
        sitekey: challenge.siteKey,
        action: purpose,
        theme: document.documentElement.dataset.lamp === 'off' ? 'dark' : 'light',
        callback: (token: string) => answer.current(token),
        'expired-callback': () => answer.current(null),
        'error-callback': () => answer.current(null),
      });
      stop = () => turnstile.remove(id);
    })().catch((failure: unknown) => {
      if (current) setError(errorText(failure));
    });
    return () => {
      current = false;
      stop();
      clearTimeout(expiry.current);
    };
  }, [purpose]);

  const tick = async () => {
    if (progress !== null || done) return;
    setProgress(0);
    setError(null);
    try {
      const kept = first.current;
      first.current = null;
      const challenge = kept && performance.now() - kept.at < FRESH_MS ? kept.challenge : await api.captcha(purpose);
      if (challenge.kind !== 'box') throw new Error('Please reload the page and try again.');
      answer.current(await solve(challenge, setProgress));
      setDone(true);
      expiry.current = window.setTimeout(() => {
        setDone(false);
        answer.current(null);
      }, ANSWER_LASTS_MS);
    } catch (failure) {
      setError(errorText(failure));
    }
    setProgress(null);
  };

  return (
    <>
      {kind === 'turnstile' ? (
        <div ref={holder} className="turnstile" />
      ) : (
        <label className="robot">
          <input type="checkbox" required checked={done} onChange={tick} />
          <span>I am not a robot</span>
          <small role="status">{progress === null ? (done ? 'Thank you' : '') : 'Checking'}</small>
          <i aria-hidden="true" style={{ scale: `${done ? 1 : (progress ?? 0)} 1` }} />
        </label>
      )}
      <Problem>{error}</Problem>
    </>
  );
}
