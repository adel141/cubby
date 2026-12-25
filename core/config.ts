import type { ShopSettings } from './types';

// Prices, delivery and districts. server/Shop/Types.cs and server/Shop/Rules.cs hold the same values,
// and a server test compares the two, so change both together.

/** What a new shop starts with. Staff change these on the Shop settings page. */
export const DEFAULT_SETTINGS: ShopSettings = {
  name: 'Cubby',
  open: true,
  notice: '',
  phone: '',
  email: '',
  insideDhakaCents: 7000,
  outsideDhakaCents: 13000,
  freeFromCents: 500000,
  maxQtyPerLine: 10,
  lowStockFrom: 5,
  paymentMethods: ['bkash', 'nagad', 'cash_on_delivery'],
};

/** The same for every shop. */
export const Config = {
  currency: 'BDT',
  locale: 'en-IN',
  /** How long items are held for an online payment, from the last try. */
  paymentWindowMinutes: 30,
  /** Orders on one page of the staff's order list. PageSize in server/Shop/ShopService.cs is the same. */
  ordersPerPage: 25,
} as const;

const wholeTaka = new Intl.NumberFormat(Config.locale, {
  style: 'currency',
  currency: Config.currency,
  currencyDisplay: 'narrowSymbol',
  maximumFractionDigits: 0,
});
const withPoisha = new Intl.NumberFormat(Config.locale, {
  style: 'currency',
  currency: Config.currency,
  currencyDisplay: 'narrowSymbol',
  minimumFractionDigits: 2,
});

/** Money is kept in poisha. Format it only to show it: ৳6,850, ৳1,00,000 or ৳70.50. */
export const formatMoney = (cents: number) => (cents % 100 ? withPoisha : wholeTaka).format(cents / 100);

/** Delivery inside this district costs insideDhakaCents; everywhere else costs outsideDhakaCents. */
export const HOME_DISTRICT = 'Dhaka';

/** The 64 districts of Bangladesh, as shoppers choose them at checkout. */
export const DISTRICTS = [
  'Bagerhat',
  'Bandarban',
  'Barguna',
  'Barishal',
  'Bhola',
  'Bogura',
  'Brahmanbaria',
  'Chandpur',
  'Chapainawabganj',
  'Chattogram',
  'Chuadanga',
  "Cox's Bazar",
  'Cumilla',
  'Dhaka',
  'Dinajpur',
  'Faridpur',
  'Feni',
  'Gaibandha',
  'Gazipur',
  'Gopalganj',
  'Habiganj',
  'Jamalpur',
  'Jashore',
  'Jhalokati',
  'Jhenaidah',
  'Joypurhat',
  'Khagrachhari',
  'Khulna',
  'Kishoreganj',
  'Kurigram',
  'Kushtia',
  'Lakshmipur',
  'Lalmonirhat',
  'Madaripur',
  'Magura',
  'Manikganj',
  'Meherpur',
  'Moulvibazar',
  'Munshiganj',
  'Mymensingh',
  'Naogaon',
  'Narail',
  'Narayanganj',
  'Narsingdi',
  'Natore',
  'Netrokona',
  'Nilphamari',
  'Noakhali',
  'Pabna',
  'Panchagarh',
  'Patuakhali',
  'Pirojpur',
  'Rajbari',
  'Rajshahi',
  'Rangamati',
  'Rangpur',
  'Satkhira',
  'Shariatpur',
  'Sherpur',
  'Sirajganj',
  'Sunamganj',
  'Sylhet',
  'Tangail',
  'Thakurgaon',
] as const;
