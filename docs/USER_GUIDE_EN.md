# Nexus ERP — User Guide & Operator Manual

[العربية](USER_GUIDE_AR.md) | [Français](USER_GUIDE_FR.md) | [English](USER_GUIDE_EN.md)

---

## Table of Contents
1. [Overview & Getting Started](#1-overview--getting-started)
   - [System Introduction](#system-introduction)
   - [First-Time Startup & Database Configuration](#first-time-startup--database-configuration)
   - [Software Activation & Trial Mode](#software-activation--trial-mode)
   - [Logging In & User Accounts](#logging-in--user-accounts)
   - [Language Switching](#language-switching)
   - [Main Dashboard Tour](#main-dashboard-tour)
   - [Multi-Tab Navigation & Global Shortcuts](#multi-tab-navigation--global-shortcuts)
2. [Point of Sale (POS) & Wholesale Sales](#2-point-of-sale-pos--wholesale-sales)
   - [POS Screen Overview](#pos-screen-overview)
   - [Starting a Sale & Invoice Numbering](#starting-a-sale--invoice-numbering)
   - [Adding Products & Barcode Scanning](#adding-products--barcode-scanning)
   - [Using Mobile Phone as a Barcode Scanner](#using-mobile-phone-as-a-barcode-scanner)
   - [Selecting Pricing Tiers](#selecting-pricing-tiers)
   - [Associating Customers & Debt Ceiling Protection](#associating-customers--debt-ceiling-protection)
   - [Adjusting Quantities & Managing Cart Items](#adjusting-quantities--managing-cart-items)
   - [Validating Sales & Printing Receipts](#validating-sales--printing-receipts)
   - [POS Keyboard Shortcuts](#pos-keyboard-shortcuts)
3. [Inventory & Stock Management](#3-inventory--stock-management)
   - [Stock Management Screen](#stock-management-screen)
   - [Adding a New Product](#adding-a-new-product)
   - [Product Image Optimization & Auto-Search](#product-image-optimization--auto-search)
   - [Managing Categories, Brands & Units](#managing-categories-brands--units)
   - [Stock Alert Thresholds & Expiration Tracking](#stock-alert-thresholds--expiration-tracking)
   - [Printing Barcode Labels](#printing-barcode-labels)
   - [Product Transaction History](#product-transaction-history)
   - [Importing & Exporting Stock Data](#importing--exporting-stock-data)
4. [Physical Stock Audit & Counting](#4-physical-stock-audit--counting)
   - [Starting an Audit Session](#starting-an-audit-session)
   - [Scanning & Manual Counting](#scanning--manual-counting)
   - [Reviewing Discrepancies (Surplus / Deficit)](#reviewing-discrepancies-surplus--deficit)
   - [Closing the Audit & Automatic Stock Adjustment](#closing-the-audit--automatic-stock-adjustment)
5. [Clients, Suppliers & Debt Management](#5-clients-suppliers--debt-management)
   - [Managing Customer Profiles & Fiscal Information](#managing-customer-profiles--fiscal-information)
   - [Tracking Customer Debts & Balances](#tracking-customer-debts--balances)
   - [Recording Customer Debt Payments](#recording-customer-debt-payments)
   - [Sending Automated WhatsApp Debt Reminders](#sending-automated-whatsapp-debt-reminders)
   - [Generating Customer Account Statements](#generating-customer-account-statements)
   - [Supplier Directory & Payables Tracking](#supplier-directory--payables-tracking)
   - [Recording Supplier Payments](#recording-supplier-payments)
6. [Purchases & Supplier Orders](#6-purchases--supplier-orders)
   - [Recording Purchase Invoices & Goods Receipts](#recording-purchase-invoices--goods-receipts)
   - [Automatic Cost & Selling Price Updates](#automatic-cost--selling-price-updates)
   - [Creating Supplier Purchase Orders](#creating-supplier-purchase-orders)
7. [Reports & Business Analytics](#7-reports--business-analytics)
   - [Sales Reports & Daily Revenue](#sales-reports--daily-revenue)
   - [Purchase Reports & Supplier Expenditures](#purchase-reports--supplier-expenditures)
   - [Stock Valuation & Low Stock Reports](#stock-valuation--low-stock-reports)
   - [Customer & Supplier Debt Ledgers](#customer--supplier-debt-ledgers)
   - [Exporting Reports to Excel & Printing PDF Summaries](#exporting-reports-to-excel--printing-pdf-summaries)
8. [Settings & Administration](#8-settings--administration)
   - [Store Profile & Business Details](#store-profile--business-details)
   - [User Accounts & Permission Roles](#user-accounts--permission-roles)
   - [Security & Administrator Passwords](#security--administrator-passwords)
   - [Financial Policies & Debt Limits](#financial-policies--debt-limits)
   - [Printer Configuration (80mm Thermal & A4 Invoices)](#printer-configuration-80mm-thermal--a4-invoices)
   - [Database Backup, Scheduled Backups & Restoration](#database-backup-scheduled-backups--restoration)
   - [Mobile Scanner Setup & Remote Cloud Relay](#mobile-scanner-setup--remote-cloud-relay)
   - [Spiritual Reminders (Dhikr Notifications)](#spiritual-reminders-dhikr-notifications)
   - [One-Click Remote Support](#one-click-remote-support)
9. [Troubleshooting & Frequently Asked Questions (FAQ)](#9-troubleshooting--frequently-asked-questions-faq)
10. [Visual Assets & Screenshot Checklist](#10-visual-assets--screenshot-checklist)

---

## 1. Overview & Getting Started

### System Introduction
**Nexus** is an all-in-one Commercial Management, Point of Sale (POS), and Inventory Control system designed specifically for small, medium, and retail businesses, wholesale distributors, and multi-user storefronts.

Nexus empowers business owners, cashiers, and inventory managers to:
- Process fast customer checkouts with instant barcode scanning.
- Accurately track inventory levels, cost margins, and expiration dates.
- Manage customer credit ceilings, record payments, and send instant WhatsApp debt reminders.
- Handle supplier purchases and generate automated replenishment orders.
- Generate clean, professional 80mm thermal receipts and A4 invoices.
- Protect business data with automatic background backups.

![Nexus Welcome Screen](images/welcome_screen.png)

---

### First-Time Startup & Database Configuration
When you open Nexus for the first time, the integrated setup wizard assists you in connecting to your local or network database:

1. **Automatic Detection:** On the database setup screen, click the **Magic Wand Button** (`Auto Detect`). The system scans your computer and configures the database connection automatically.
2. **Manual Configuration (Network / Multi-PC Setup):**
   - **Server:** Enter `localhost` for a single workstation, or the Server IP address (e.g., `192.168.1.50`) if connecting cashier terminals to a central master computer.
   - **Database Name / Path:** The file path to your database file.
   - **User & Password:** Enter the authorized database credentials.
3. **Test Connection:** Click **Test Connection**. A green indicator confirms that Nexus is communicating with your database storage.

> **Tip:** In 99% of single-computer installations, simply clicking **Auto Detect** is all that is required.

---

### Software Activation & Trial Mode
Nexus displays your license status in the login panel and on the top-right corner of the main window:

- **Free Trial Mode:** If your copy is running on trial, the badge displays `Trial: X days remaining`. You have full access to all features during this period.
- **Activating Nexus Pro:**
  1. On the activation card, locate your unique **Machine Code** (Hardware ID).
  2. Click the **Copy** button next to your Machine Code and send it to your authorized distributor or developer.
  3. Enter the received activation key into the **Activation Key** field and click **Activate**.
  4. The license badge will update to **Nexus Pro** with a gold crown icon.

![License Activation Window](images/license_activation.png)

---

### Logging In & User Accounts
1. Enter your assigned **Username** and **Password**.
2. Click the **Eye Icon** next to the password box to reveal or hide typed characters.
3. Check **Remember Me** if you are operating on a secure private computer to speed up future logins.
4. Click **Sign In** (or press `Enter`).

> **Warning:** Never share your Administrator login credentials with temporary or cashier staff. Always create dedicated user accounts with restricted permissions.

---

### Language Switching
Nexus supports three languages with immediate visual adaptation:
- **Arabic (العربية):** Full right-to-left (RTL) interface optimized for Arabic business terminology.
- **French (Français):** Left-to-right (LTR) standard commercial terminology.
- **English:** Left-to-right (LTR) international business standard.

**To switch language:**
1. Navigate to **Settings** (`Paramètres` / `الإعدادات`) from the left navigation bar.
2. Select the **System** tab.
3. Choose your preferred language from the **Language** dropdown.
4. Restart Nexus or accept the prompt to apply the new interface language immediately.

---

### Main Dashboard Tour
Upon logging in, the **Dashboard** serves as your daily business command center:

![Main Dashboard](images/dashboard_overview.png)

The dashboard provides:
- **Daily Key Performance Indicators (KPIs):**
  - **Sales Today (Blue):** Total turnover and count of sales completed today.
  - **Active Clients & Suppliers (Green):** Count of active commercial partners.
  - **Stock Alerts (Red):** Products that have reached or fallen below their minimum safety threshold.
  - **Outstanding Debts (Amber):** Total customer credit balance awaiting payment.
- **Recent Activity Feed:** Real-time log of recent transactions, sales, and purchases.
- **Quick Action Bar (Right Sidebar):**
  - **New Sale:** Opens the POS cash register window immediately.
  - **New Client:** Quickly register a new customer profile.
  - **New Supplier:** Add a new distributor or supplier.
  - **New Purchase:** Record an incoming vendor shipment.
- **Low Stock Spotlight:** Displays critical items nearing out-of-stock condition with their remaining quantities.

---

### Multi-Tab Navigation & Global Shortcuts
Nexus features a web-browser style tab bar at the top of the screen, allowing you to multitask across different pages without losing your current progress (e.g., maintaining an active sale while checking customer debt).

| Shortcut | Action | Description |
| :--- | :--- | :--- |
| `Ctrl + Tab` | Next Tab | Switch to the next open module tab |
| `Ctrl + Shift + Tab` | Previous Tab | Switch to the previous module tab |
| `Ctrl + 1` to `Ctrl + 9` | Direct Jump | Jump directly to tab number 1 through 9 |
| `Ctrl + W` | Close Tab | Close the currently active tab (Dashboard cannot be closed) |
| `+` Button | New Tab | Open a new dashboard tab instance |

---

## 2. Point of Sale (POS) & Wholesale Sales

### POS Screen Overview
The **Sales & POS** interface (`WholesalePage`) is built for maximum speed and simplicity. It is divided into two primary sections:

1. **Catalog Panel (Left):** Visual display of products with pictures, titles, reference numbers, current stock counters, and pricing.
2. **Active Cart & Checkout Panel (Right):** The customer's shopping cart, pricing tier selector, client association, discount summary, total calculations, and validation buttons.

![POS Screen Overview](images/pos_overview.png)

---

### Starting a Sale & Invoice Numbering
Every sale is automatically assigned a sequential invoice identifier (e.g., `20261123001`) displayed in the top header badge. You do not need to generate numbers manually.

---

### Adding Products & Barcode Scanning
You can add products to the cart using three fast methods:

1. **Hardware Barcode Scanner:**
   - Ensure the scanner mode is active (`F4` or toggle the barcode button in the toolbar).
   - Point your USB barcode scanner at the product packaging. The item is instantly recognized and added to the cart. Scanning the same item multiple times increases its quantity automatically.
2. **Keyboard Search (`Ctrl + F`):**
   - Press `Ctrl + F` to focus the search box.
   - Type any portion of the product's name, reference code, or barcode. The product list filters in real time.
   - Press `Enter` or click the green **(+)** button on the product card to add it to the cart.
3. **Visual Click:**
   - Browse the catalog, filter by **Brand** (`F6`) or **Category** (`F8`), and click the green **(+)** button on any card.

---

### Using Mobile Phone as a Barcode Scanner
If you do not have a dedicated USB barcode scanner, or need cashiers and warehouse stockers to scan items wirelessly:

1. In Nexus, open **Settings** > **System** or open the **Mobile Scanner QR Dialog**.
2. Scan the displayed QR code with your Android or iPhone camera.
3. Open the linked Nexus Web Scanner page on your phone.
4. Any barcode scanned with your smartphone camera is instantly transmitted over Wi-Fi (or 4G Cloud Relay) directly into your active Nexus cash register!

---

### Selecting Pricing Tiers
Nexus supports multi-tier pricing for every product:
- **Retail Price (*Prix Détail*):** Standard shelf price for regular consumers.
- **Wholesale Price (*Prix Gros*):** Discounted unit rate for bulk buyers.
- **Semi-Wholesale (*Prix Demi-Gros*):** Intermediate volume rate.
- **Special Tier (*Prix 4*):** Custom contract price.

To change pricing for the entire invoice, select your tier from the **Price Type** dropdown in the top bar. All cart items adjust their calculations instantly.

---

### Associating Customers & Debt Ceiling Protection
By default, sales are registered to the **Walk-in / Passenger Customer** (*Client Passager*).

**To associate a specific registered customer:**
1. Click **Select Client** (or press `F7`).
2. Search for the customer by name or phone number and press `Enter`.
3. The customer's name and existing outstanding debt balance appear on the header.

#### Debt Ceiling & Credit Protection
If an associated customer has a configured credit limit (e.g., maximum allowed debt of 50,000 DA):
- If the current sale causes their total debt to exceed this ceiling, Nexus triggers an automatic alert.
- **Warning Policy:** Prompts the cashier with the exact numbers to confirm authorization.
- **Strict Policy:** Blocks the sale until an authorized Manager or Administrator inputs their override password.

---

### Adjusting Quantities & Managing Cart Items
Inside the cart panel on the right:
- **Increase / Decrease Quantity:** Click the **(+)** or **(-)** buttons on the cart card.
- **Direct Quantity Input:** Click directly on the quantity number box, type the new quantity (e.g., `12`), and press `Enter`.
- **Remove an Item:** Click the red **Trash Can** icon to remove the item from the current ticket.

---

### Validating Sales & Printing Receipts
1. Check the highlighted green **Total Amount** box.
2. Ensure the **Ticket** switch is turned **ON** if you wish to print a thermal receipt (or press `Ctrl + T`).
3. Select your receipt printer from the dropdown (or press `Ctrl + P`).
4. Click **Validate** (or press `F5`).
5. A green checkmark confirmation appears, the receipt prints automatically, the stock quantities are deducted from inventory, and the cart resets for the next customer.

> **Tip:** Press `F2` at any time before validation to clear the cart and cancel the transaction.

---

### POS Keyboard Shortcuts Summary

| Key Shortcut | Action | Description |
| :--- | :--- | :--- |
| `F2` | Cancel Sale | Clears the active cart and resets the register |
| `F3` | Reprint / Preview | Previews the thermal receipt ticket for reprinting |
| `F4` | Scanner Toggle | Turns continuous barcode scanner focus on/off |
| `F5` | Validate Sale | Confirms transaction, deducts stock, and prints |
| `F6` | Brand Filter | Opens quick filter list by brand/manufacturer |
| `F7` | Pick Customer | Opens customer selector dialog |
| `F8` | Category Filter | Opens quick filter list by category |
| `F9` | Refresh Catalog | Reloads products and updated stock balances |
| `Ctrl + T` | Toggle Ticket | Switches receipt printing ON / OFF |
| `Ctrl + P` | Select Printer | Focuses and opens the printer selection list |
| `Ctrl + F` | Search Products | Moves cursor directly to the product search input |

---

## 3. Inventory & Stock Management

### Stock Management Screen
Access **Stock Management** from the sidebar (`Stock` > `Stock Management`). This window gives you full visibility over your entire warehouse or retail floor.

![Stock Management Screen](images/stock_management.png)

- **Header Counters:** Shows total catalog count, number of products in healthy stock, items with low stock warnings, and completely out-of-stock items.
- **Filter Bar:** Filter items by Brand, Category, or Stock Condition (In Stock / Low Stock / Out of Stock).

---

### Adding a New Product
Click the green **Add Product** button (or press the shortcut button in the toolbar) to open the **Product Details Dialog**:

![Add Product Dialog](images/product_dialog.png)

1. **General Details:**
   - **Reference:** Enter your internal SKU code or catalog number.
   - **Barcode:** Scan the product's barcode directly into the box, or click **Generate Barcode (`Ctrl + G`)** to create a unique internal barcode.
   - **Designation:** Enter the clear, full commercial name of the item.
   - **Brand / Category:** Select existing categories or type a new one directly into the editable box.
2. **Units & Stock Limits:**
   - **Unit:** Select product unit (Piece, Box, Pack, Kilogram, Meter, etc.). To create new units, use **Edit Units**.
   - **Quantity:** Enter current initial on-shelf stock quantity.
   - **Min Stock Alert:** The safety threshold (e.g., `5`). When stock drops to or below this number, Nexus flags it with a red warning badge.
3. **Pricing & Taxes:**
   - **Purchase Price (*Prix d'Achat*):** Your cost per unit from the supplier.
   - **Wholesale Price (*Prix de Gros*):** Price for bulk buyers.
   - **Retail Price (*Prix de Détail*):** Standard consumer shelf price.
   - **TVA (%):** Value Added Tax rate (if applicable).
   - **Prices 3 & 4:** Optional auxiliary price tiers.
4. Click **Save (`Ctrl + S`)**.

---

### Product Image Optimization & Auto-Search
High-resolution images slow down POS registers. Nexus includes intelligent image handling:
- **Automatic Web Search (`Ctrl + A`):** Click **Auto** (`Recherche Auto`). Nexus searches the web using the product designation, downloads the official product image, compresses it to an optimal format, and attaches it automatically!
- **Choose Image (`Ctrl + I`):** Browse your computer to upload a custom picture.

---

### Managing Categories, Brands & Units
- **Categories & Brands:** Simply type a new category or brand name into the box when adding or editing any product. Nexus saves it automatically for future selection.
- **Units of Measure:** Click **Edit Unit** on the stock toolbar to define custom packaging units (e.g., *Carton of 24*, *Pair*, *Set*).

---

### Stock Alert Thresholds & Expiration Tracking
- **Low Stock Indicator:** Any product whose quantity is less than or equal to `Min Stock` appears highlighted in amber/red on the dashboard and in the stock list.
- **Expiration Dates:** When enabled, Nexus tracks expiry dates on perishable goods and prevents cashiers from selling expired items during checkout.

---

### Printing Barcode Labels
Click **Generate Barcode** from the stock toolbar to open the **Barcode Printing Dialog**:
- Print adhesive shelf tags or packaging barcode stickers.
- Customize product name display, price tag inclusion, and label quantities.
- Works with dedicated thermal label printers (e.g., Xprinter, Zebra) and standard A4 sticker paper.

---

### Product Transaction History
To investigate quantity changes or audit sales history for any product:
1. Select the item in the stock table.
2. Click **History** (`Historique`).
3. Nexus displays a chronological ledger of every sale, purchase reception, customer return, or inventory adjustment involving that item, including dates and operating cashier names.

---

### Importing & Exporting Stock Data
- **Export to Excel:** Click **Export** on the toolbar to export your entire inventory with quantities, purchase values, and selling prices to an Excel `.xlsx` spreadsheet for external accounting or auditing.
- **Print Stock Sheet:** Click **Print** to produce a clean printable inventory sheet.

---

## 4. Physical Stock Audit & Counting

The **Physical Inventory / Audit** module (`InventairePage`) is used for monthly, quarterly, or annual warehouse counts to ensure physical goods match software records.

![Physical Stock Audit](images/stock_audit.png)

### Starting an Audit Session
1. Navigate to **Stock** > **Physical Inventory** (`Inventaire physique`).
2. Click **New Inventory** (`Nouveau`).
3. Nexus initializes an active counting session. The status bar displays `0 / X products counted`.

### Scanning & Manual Counting
1. Take a barcode scanner (USB or mobile phone) through your aisles.
2. Scan each item on the shelf. Each scan increments the counted quantity.
3. If an item has high volume (e.g., 50 boxes), double-click the item row or scan its barcode once, then enter the counted number directly into the **Counted Quantity** dialog.

### Reviewing Discrepancies (Surplus / Deficit)
The grid displays a clear comparison:
- **Theoretical Stock:** Quantity registered in the database before the audit.
- **Counted Quantity:** Physical units counted on shelves.
- **Variance (*Écart*):** 
  - Green checkmark: Exact match.
  - Red / Amber number: Shortage (deficit) or overage (surplus).

### Closing the Audit & Automatic Stock Adjustment
1. Review all variances with the store manager.
2. Click **Close Session** (`Clôturer`).
3. Nexus prompts for confirmation:
   > **Warning:** Closing this session will overwrite database quantities with the counted quantities.
4. Click **Yes**. All stock quantities are instantly adjusted to reality, and an audit report is generated for accounting.

---

## 5. Clients, Suppliers & Debt Management

### Managing Customer Profiles & Fiscal Information
Access **Clients** from the main menu (`CustomersPage`):

![Customer Directory](images/customers_overview.png)

- **Add Customer:** Click **New Client** (`Nouveau Client`).
- **Profile Fields:** Name, Phone Number, City, Full Address, and Fiscal Data (NIF, NIS, RC, ART, ICE) required for official commercial invoicing.
- **Credit Ceiling (*Plafond de Crédit*):** Set the maximum permissible debt allowed for this customer (e.g., `100,000 DA`). Set to `0` for unlimited.

---

### Tracking Customer Debts & Balances
The customer directory header displays aggregate financial health at a glance:
- **Active Clients:** Count of registered customers.
- **Total Credit:** Total volume of purchases bought on credit.
- **Total Payments:** Total cash received from clients.
- **Remaining Debt (*Reste*):** Current total unpaid debt owed to your business.

Selecting any customer in the list displays their complete profile card on the right panel, including phone number, address, and exact current debt highlighted in purple.

---

### Recording Customer Debt Payments
When a customer pays down part or all of their debt:
1. Select the customer in the table.
2. Click **Add Payment** (`Versement`).
3. The **Payment Dialog** appears:
   - Displays current outstanding debt.
   - Enter the **Amount Paid** (e.g., `15,000 DA`).
   - Add optional notes (e.g., *Check number, Bank transfer reference, Cash*).
4. Click **Save**. The customer's debt balance decreases immediately, and a payment receipt can be printed.

---

### Sending Automated WhatsApp Debt Reminders
Nexus integrates one-click debt collection alerts without manual typing:
1. Select a customer who has an outstanding debt balance.
2. Click **WhatsApp** on the toolbar.
3. Nexus formats a polite, professional message containing the customer's name, store name, current balance, and contact number.
4. WhatsApp Web or Desktop opens automatically with the message pre-filled and ready to send!

---

### Generating Customer Account Statements
To provide a customer with a formal statement of account:
1. Select the customer and click **Statement** (`Relevé`).
2. Nexus generates a comprehensive PDF Account Statement listing:
   - All past invoices with dates and totals.
   - All payment installments received.
   - Current net balance due.
3. Print the document or save it as a PDF to share via email or WhatsApp.

---

### Supplier Directory & Payables Tracking
Access **Suppliers** (`Fournisseurs`) from **Purchases** > **Suppliers List**:
- Track distributor names, phone contacts, sales representative details, and bank information.
- View total liabilities (money your store owes to suppliers for received stock shipments).

### Recording Supplier Payments
When paying your suppliers:
1. Select the supplier in the list.
2. Click **Add Payment** (`Règlement`).
3. Enter the paid amount and payment method.
4. Confirm to reduce your accounts payable balance.

---

## 6. Purchases & Supplier Orders

### Recording Purchase Invoices & Goods Receipts
When new merchandise arrives at your warehouse or retail shop:
1. Navigate to **Purchases** > **Purchases Management** (`Gestion des achats`).
2. Click **New Purchase** (`Nouvel Achat`).
3. In the purchase dialog:
   - Select the **Supplier**.
   - Enter the vendor's **Invoice / Delivery Note Number** (*N° Bon / Facture*).
   - Enter the reception date.
4. **Add Merchandise Lines:**
   - Select or scan the received products.
   - Enter the received **Quantity**.
   - Enter the **Purchase Cost** per unit.
   - Update the expected **Wholesale** and **Retail Selling Prices**.
5. Enter any upfront payment made to the supplier; the remainder is automatically credited to the supplier's balance.
6. Click **Save**.

![Purchase Reception Dialog](images/purchase_dialog.png)

---

### Automatic Cost & Selling Price Updates
When you save a purchase with updated costs, Nexus updates your product catalog:
- Increases stock quantities immediately.
- Updates the average cost and current purchase price.
- Prompts you if you wish to adjust shelf selling prices to maintain your profit margins.

---

### Creating Supplier Purchase Orders
To place orders with suppliers before delivery:
1. Open **Supplier Order** (`Bon de commande fournisseur`).
2. Select the target supplier.
3. Click **Add Low Stock Items** to automatically pull all products from that supplier that have reached their minimum alert thresholds!
4. Adjust desired order quantities.
5. Print the official purchase order or export it to send to your distributor representative.

---

## 7. Reports & Business Analytics

Nexus includes a centralized reports engine (`ReportsPage`) providing deep visibility into your store's performance.

![Sales Reports Screen](images/reports_overview.png)

### Sales Reports & Daily Revenue
Navigate to **Reports** > **Sales Reports**:
- **Date Filters:** Filter transactions by Today, Yesterday, This Week, This Month, or any Custom Date Range (`From` / `To`).
- **Customer Filter:** View all sales or isolate purchases made by a single account.
- **Summary Statistics:** View total invoice count, gross revenue, net discounts given, and total cash collected.
- **Invoice Inspection:** Double-click any row to view its individual line items, cashier name, and timestamp.

---

### Purchase Reports & Supplier Expenditures
Navigate to **Reports** > **Purchases Reports**:
- Review merchandise expenditure by supplier or date.
- Track total stock investments and payment installments made to vendors.

---

### Stock Valuation & Low Stock Reports
Navigate to **Reports** > **Stock Reports**:
- **Total Stock Valuation:** Calculates the total monetary worth of your entire inventory at purchase cost vs. projected retail value.
- **Critical Stock Sheet:** Generate an exportable list of all depleted items for purchasing decisions.

---

### Customer & Supplier Debt Ledgers
- View a consolidated debt ledger ranking customers with the highest outstanding credit balances.
- Identify overdue accounts and track collection progress.

---

### Exporting Reports to Excel & Printing PDF Summaries
Every report screen in Nexus includes two export options:
- **Print / Preview:** Opens a clean, formatted report preview with store headers, date timestamps, and signature blocks.
- **Export to Excel:** Generates a structured spreadsheet file ready for accounting, tax filing, or backup archives.

---

## 8. Settings & Administration

Access the administration center by clicking **Settings** (`Paramètres`) on the left navigation bar.

![Settings Navigation](images/settings_overview.png)

### Store Profile & Business Details
Under the **General** tab:
- **Store Name:** Appears on the window title, all receipts, and invoice headers.
- **Phone Numbers & Address:** Printed on customer receipts for customer service.
- **Commercial Identification:** RC, NIF, NIS, Article number (ART).
- **Store Logo:** Upload your company logo to be printed on receipts and A4 invoices.

---

### User Accounts & Permission Roles
Under the **Users** tab, administrators can create and manage employee accounts with specific roles:

![User Permissions Dialog](images/user_permissions.png)

#### Permission Matrix

| Module / Permission | Admin | Manager | Cashier | Accountant |
| :--- | :---: | :---: | :---: | :---: |
| Point of Sale & Selling (`CanSell`) | Yes | Yes | Yes | No |
| Purchases & Supplier Bills (`CanBuy`) | Yes | Yes | No | Yes |
| Stock Editing & Inventory (`CanAccessStock`) | Yes | Yes | No | Read-Only |
| Customer Directory & Debt (`CanManageClients`) | Yes | Yes | Limited | Yes |
| Supplier Directory (`CanManageSuppliers`) | Yes | Yes | No | Yes |
| View Financial Reports | Yes | Yes | No | Yes |
| Modify System Settings & Backups | Yes | No | No | No |

---

### Security & Administrator Passwords
Under the **Security** tab:
- Change the Master Administrator password.
- Set an **Admin Override PIN** used to unlock special actions on cashier terminals (e.g., selling beyond credit ceilings, applying special manual discounts, or deleting historical transactions).

---

### Financial Policies & Debt Limits
Under the **Finance** tab:
- Configure default store credit ceiling limits.
- Set the **Credit Policy Action**:
  - `Warning Only`: Cashier sees an alert dialog with client debt status and can confirm to proceed.
  - `Strict Admin Lock`: POS register blocks the sale completely until an Administrator inputs their password.

---

### Printer Configuration (80mm Thermal & A4 Invoices)
Under the **Printing** tab:
- **Thermal Receipt Printer (80mm / 58mm):** Select your primary POS receipt printer from the dropdown list.
- **Document / Invoice Printer (A4):** Select your standard laser or inkjet printer for formal invoices and account statements.
- **Auto-Print on Validation:** Enable this switch so that receipts print immediately upon clicking Validate (`F5`) without prompting.

---

### Database Backup, Scheduled Backups & Restoration
Data safety is critical for retail and wholesale businesses.

#### Automatic Background Backups
Nexus contains an automated background backup service:
- Backs up your complete database **every 3 hours** automatically while Nexus is running.
- Archives are saved with timestamps in your secure application data folder.

#### Manual Backup
Under **Settings** > **Maintenance**:
1. Click **Create Backup Now** (`Sauvegarder maintenant`).
2. Choose a destination folder (e.g., a secondary hard drive, USB flash drive, or cloud-synced folder like Google Drive or OneDrive).
3. Nexus creates a compressed backup file within seconds.

> **Warning:** Always keep a copy of your database backups on an external USB flash drive or secure cloud storage to protect against computer hardware failures or theft!

#### Restoring a Database
1. Under **Maintenance**, click **Restore Database** (`Restaurer`).
2. Select the backup file (`.fbk` or `.fdb`).
3. Confirm the restoration. Nexus validates file integrity and restores your complete business data.

---

### Mobile Scanner Setup & Remote Cloud Relay
Under **Settings** > **System**:
- **Local Wi-Fi Pairing:** Scan the on-screen QR code with any smartphone connected to the same store Wi-Fi network to start scanning barcodes directly into your register.
- **Remote 4G Cloud Relay:** If cashiers or warehouse staff are on cellular mobile data (4G/5G) or separate networks, enable the Cloud Relay Tunnel for encrypted remote barcode scanning from anywhere.

---

### Spiritual Reminders (Dhikr Notifications)
Nexus features an integrated Islamic reminder system (`AthkarService`):
- Non-intrusive notification popups appear periodically displaying authentic Dhikr (e.g., *Subhan Allah, Alhamdulillah*).
- You can enable/disable these reminders or adjust their frequency interval in **Settings** > **System**.

---

### One-Click Remote Support
Need help or technical troubleshooting from the developer?
1. On the Login screen or **About** page, click the blue **RustDesk Remote Support** button (`Assistance à distance`).
2. Nexus launches the secure remote support tool instantly.
3. Share your displayed ID with technical support (Imad Slm via WhatsApp or Phone) for instant remote assistance.

---

## 9. Troubleshooting & Frequently Asked Questions (FAQ)

### Q1: The receipt printer is not printing when I validate a sale.
- **Check Hardware:** Ensure the thermal printer is powered ON, paper roll is inserted correctly, and USB cable is connected.
- **Check Ticket Toggle:** Make sure the **Ticket switch** on the bottom right of the POS screen is turned **ON** (`Ctrl + T`).
- **Check Printer Selection:** In POS screen or **Settings > Printing**, ensure the correct printer is selected from the printer dropdown list.

### Q2: Nexus says "Database Disconnected" on startup.
- Click the **Wand Magic button (`Auto Detect`)** on the database setup card.
- If using a network server setup, verify that the Server PC is turned on and that your terminal can reach its IP address over the network.
- Ensure Windows Firewall on the server PC allows traffic on port `3050`.

### Q3: A cashier cannot access the Stock or Reports menu.
- The logged-in user account does not have permission to view that module.
- An Administrator must log in, open **Settings > Users**, edit that cashier's account, and check the required permission boxes (`CanAccessStock`, `CanSell`, etc.).

### Q4: Customer exceeded credit ceiling during checkout. What should I do?
- If the policy requires Admin override, call the store manager to enter their administrator credentials into the authorization prompt.
- Alternatively, collect an immediate cash payment from the customer using **Add Payment** in the Clients page to reduce their balance below the threshold.

### Q5: How do I move Nexus to a brand new computer?
1. On the old PC, go to **Settings > Maintenance** and click **Create Backup**. Save the file to a USB flash drive.
2. Install Nexus on the new PC.
3. On the login screen or settings, click **Restore**, select the backup file from your USB flash drive, and restart the application.

---

## 10. Visual Assets & Screenshot Checklist

To complete this manual with your actual store imagery, capture the following screenshots and place them in the `docs/images/` directory:

1. `images/welcome_screen.png` — The Login Window showing Brand panel, developer contact, and login form.
2. `images/license_activation.png` — The License step showing Machine Code (HWID) and activation box.
3. `images/dashboard_overview.png` — The main Dashboard showing KPI cards, activity feed, and quick actions.
4. `images/pos_overview.png` — The complete Point of Sale (`WholesalePage`) screen with active cart.
5. `images/stock_management.png` — The Stock inventory management table and top statistics.
6. `images/product_dialog.png` — The Add/Edit Product window showing multi-tier pricing and image preview.
7. `images/stock_audit.png` — The Physical Inventory audit counting page with discrepancy columns.
8. `images/customers_overview.png` — The Customer directory showing debt cards and toolbar buttons.
9. `images/purchase_dialog.png` — The Purchase reception dialog with supplier selection and cost inputs.
10. `images/reports_overview.png` — The Sales Reports analytics page with date filters and preview.
11. `images/settings_overview.png` — The Settings menu with the navigation tabs.
12. `images/user_permissions.png` — The User creation dialog showing role checkboxes and permissions.

---
*Nexus Commercial ERP & Point of Sale System — Official User Manual.*
