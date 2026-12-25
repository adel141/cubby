import '@fontsource-variable/anek-bangla/wdth.css';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter, MemoryRouter } from 'react-router';
import { App } from './App';
import { CartProvider } from './state/cart';
import { SessionProvider } from './state/session';
import { ShopProvider } from './state/shop';

// The demo is one file that may be opened straight from a folder, where addresses cannot change, so it keeps its pages
// in memory. The real shop has an address for each page.
const Router = import.meta.env.MODE === 'demo' ? MemoryRouter : BrowserRouter;

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Router>
      <ShopProvider>
        <SessionProvider>
          <CartProvider>
            <App />
          </CartProvider>
        </SessionProvider>
      </ShopProvider>
    </Router>
  </StrictMode>,
);
