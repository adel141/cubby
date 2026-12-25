import { Link, Route, Routes } from 'react-router';
import { Layout } from './components/Layout';
import { EmptyPanel } from './components/Pieces';
import { Account } from './pages/Account';
import { AdminArea } from './pages/admin/Admin';
import { Coupons } from './pages/admin/Coupons';
import { Customers } from './pages/admin/Customers';
import { Dashboard } from './pages/admin/Dashboard';
import { Orders } from './pages/admin/Orders';
import { EditProduct } from './pages/admin/ProductEditor';
import { Products } from './pages/admin/Products';
import { Security } from './pages/admin/Security';
import { Settings } from './pages/admin/Settings';
import { Staff } from './pages/admin/Staff';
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
        <Route path="admin" element={<AdminArea />}>
          <Route index element={<Dashboard />} />
          <Route path="orders" element={<Orders />} />
          <Route path="products" element={<Products />} />
          <Route path="products/:id" element={<EditProduct />} />
          <Route path="customers" element={<Customers />} />
          <Route path="settings" element={<Settings />} />
          <Route path="coupons" element={<Coupons />} />
          <Route path="staff" element={<Staff />} />
          <Route path="security" element={<Security />} />
        </Route>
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
