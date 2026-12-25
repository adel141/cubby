import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { User } from '../../../core/types';
import { api } from '../api';

// Who is signed in, as the server says. The role decides only which links show: the server checks it on every
// staff request.

interface SessionState {
  user: User | null;
  /** False until the server has answered. */
  ready: boolean;
  setUser: (user: User | null) => void;
}

const SessionContext = createContext<SessionState | null>(null);

export function SessionProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<User | null>(null);
  const [ready, setReady] = useState(false);
  useEffect(() => {
    api
      .session()
      .then(setUser, () => {})
      .finally(() => setReady(true));
  }, []);
  return <SessionContext value={{ user, ready, setUser }}>{children}</SessionContext>;
}

export function useSession() {
  const state = useContext(SessionContext);
  if (!state) throw new Error('useSession needs SessionProvider');
  return state;
}
