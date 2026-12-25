import { useSyncExternalStore } from 'react';

// One on/off for everything: the Dark mode switch, the lamps in the landing rooms and the button on a lamp's page.
// The script in client/index.html set it before anything was drawn. On is light mode.

const KEY = 'cubby-lamp';
const root = document.documentElement;
const listeners = new Set<() => void>();
let on = root.dataset.lamp !== 'off';

export const lampIsOn = () => on;

export function switchLamp() {
  on = !on;
  root.dataset.lamp = on ? 'on' : 'off';
  try {
    localStorage.setItem(KEY, on ? 'on' : 'off');
  } catch {
    // Storage can be refused, as in some private windows. The choice then lasts until the page closes.
  }
  for (const listener of listeners) listener();
}

/** Calls back each time the lamp switches. Returns how to stop. */
export function onLampSwitch(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export const useLamp = () => useSyncExternalStore(onLampSwitch, lampIsOn);
