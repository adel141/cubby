import { Link, Route, Routes } from 'react-router';
import { Layout } from './components/Layout';
import { EmptyPanel } from './components/Pieces';
import { Account } from './pages/Account';
import { Cart } from './pages/Cart';
import { Checkout } from './pages/Checkout';
import { Credits } from './pages/Credits';
import { Home } from './pages/Home';
import { Order } from './pages/Order';
import { Product } from './pages/Product';
import { Shop } from './pages/Shop';
import { TestPayment } from './pages/TestPayment';

/** Every page of the shop. The server sends this app for any address that is not a file or under /api. */
export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<Home />} />
        <Route path="shop" element={<Shop />} />
        <Route path="product/:slug" element={<Product />} />
        <Route path="cart" element={<Cart />} />
        <Route path="checkout" element={<Checkout />} />
        <Route path="order/:token" element={<Order />} />
        <Route path="test-payment/:token" element={<TestPayment />} />
        <Route path="credits" element={<Credits />} />
        <Route path="account" element={<Account />} />
        <Route
          path="*"
          element={
            <EmptyPanel title="Page not found">
              <Link className="button" to="/">
                Go home
              </Link>
            </EmptyPanel>
          }
        />
      </Route>
    </Routes>
  );
}
