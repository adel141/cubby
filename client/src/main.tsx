import '@fontsource-variable/anek-bangla/wdth.css';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router';
import { App } from './App';
import { CartProvider } from './state/cart';
import { SessionProvider } from './state/session';
import { ShopProvider } from './state/shop';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <ShopProvider>
        <SessionProvider>
          <CartProvider>
            <App />
          </CartProvider>
        </SessionProvider>
      </ShopProvider>
    </BrowserRouter>
  </StrictMode>,
);
