# An Roastery — Specialty Cafe POS, KDS & Operations API (`CoffeeShopSolution`)

Production-grade **ASP.NET Core 8** backend powering **An Roastery** ([`CoffeeShopFrontend`](https://github.com/hoang-IT-eng/CoffeeShopFrontend)) — a specialty roastery floor Point-of-Sale (POS), real-time Barista Kitchen Display System (KDS), spatial table studio, BOM recipe inventory engine, cashier drawer reconciliation ledger, and daypart analytics suite.

---

## Architecture Overview

```mermaid
flowchart LR
    subgraph Client["React 18 POS & KDS Workspace (CoffeeShopFrontend)"]
        POS["Counter POS & Floor Studio"]
        KDS["Barista KDS Kanban"]
        BO["Cash Shift, Inventory & Analytics"]
    end

    subgraph API["ASP.NET Core 8 Host (CoffeeShop)"]
        CTRL["CafeApiController (/api/*)"]
        SIM["PaySimController (/pay/sim/*)"]
        HUB["KitchenHub SignalR (/hubs/kitchen)"]
        AUTH["ASP.NET Core Identity (AnRoastery.Auth)"]
    end

    subgraph Domain["Application Services & Unit of Work"]
        OS["OrderService"]
        IS["InventoryService (BOM Engine)"]
        PS["PaymentService"]
        SS["ShiftService (Drawer Ledger)"]
        CS["CustomerService (CRM Tiers)"]
        UOW["UnitOfWork + Generic Repositories"]
    end

    DB[("SQL Server (EF Core 8)")]

    POS -->|REST JSON + Cookie Auth| CTRL
    BO -->|REST JSON + Cookie Auth| CTRL
    KDS <-->|WebSocket Real-Time Events| HUB
    SIM --> PS
    CTRL --> AUTH
    CTRL --> OS & IS & PS & SS & CS
    OS & IS & PS & CS --> UOW
    SS --> DB
    UOW --> DB
```

### Technology Stack

| Layer | Technology |
| :--- | :--- |
| **Runtime & Web Framework** | .NET 8 (`net8.0`), ASP.NET Core Web API & MVC (for hosted QR payment simulator) |
| **Data Access & ORM** | Entity Framework Core 8 (`Microsoft.EntityFrameworkCore.SqlServer` 8.0.10), Code-First Migrations |
| **Architecture Pattern** | Service Layer + Unit of Work (`IUnitOfWork`) + Generic & Specialized Repositories |
| **Authentication & RBAC** | ASP.NET Core Identity (`ApplicationUser`, `IdentityRole`) with `HttpOnly` sliding session cookies (`AnRoastery.Auth`) |
| **Real-Time Messaging** | ASP.NET Core SignalR (`KitchenHub` at `/hubs/kitchen`) |
| **Cloud CI/CD** | GitHub Actions (`.github/workflows/master_coffeeshop-huy-api.yml`) deploying to **Azure App Service** (`coffeeshop-huy-api`) |

---

## Core Operational Capabilities

### 1. Real-Time Barista KDS & Ticket Lifecycle (`KitchenHub`)
Authenticated baristas and floor runners join the `kitchen` SignalR group automatically upon connecting to `/hubs/kitchen`. Every ticket mutation broadcasts rich order payloads in real time:
- **`orderCreated`** — Emitted when POS Counter or Floor Studio submits a new dine-in or takeaway ticket.
- **`orderStatusChanged`** — Emitted across KDS bumps (`New` -> `Processing` -> `Ready` -> `Completed`).
- **`orderCancelled`** — Emitted when a ticket is voided, automatically releasing idle tables.

### 2. Bill-of-Materials (BOM) Recipe Deduction & Par-Level Stock Control
Each `MenuItem` links to raw roastery ingredients (`InventoryItem`) via `MenuItemRecipe` gram/ml/unit quantities:
- **Pre-Flight Availability Check**: `CheckAvailabilityWithDetailsAsync` verifies sufficient ingredient stock before accepting an order or bumping to `Ready`.
- **Automatic Deduction & Restock**: Bumping an order to `Ready` deducts exact BOM ingredient quantities; cancelling a `Ready` or `PendingMobilePayment` ticket automatically restocks those ingredients via `RestockFromOrderAsync`.
- **Expiry & Par Alerts**: Tracks both low-stock par thresholds (`Quantity <= MinimumThreshold`) and 7-day near-expiry / expired batches.

### 3. Cashier Shift Ledger, Petty Cash & Blind Count Reconciliation
`ShiftService` manages cash drawer accountability across staff handovers:
- **Opening Float & Live Tender Aggregation**: Tracks opening cash float alongside real-time `Cash`, `Card`, and `MobileSim` (VietQR / e-wallet) settlements recorded since `OpenedAt`.
- **Petty Cash Paid-In / Paid-Out Events**: Records mid-shift drawer additions (small-bill change drops) and disbursements (ice delivery, fresh milk/citrus runs) directly into `ExpectedCash`.
- **End-of-Shift Blind Count Variance**: Accepts the cashier's physical drawer count (`ActualCash`), computes exact over/short `Variance = ActualCash - ExpectedCash`, seals shift totals, and archives the record for audit history.

### 4. Multi-Tender Settlement, VietQR Simulation & Loyalty CRM
- Supports instant **Cash**, **Card**, and asynchronous **MobileSim** QR checkout (`/pay/sim/{paymentId}` + `/api/payments/{id}/simulate-callback` webhook).
- Automatically accrues customer loyalty points (`1 point` per `10,000 VND`), increments lifetime spend, and upgrades membership tiers (`Bronze` -> `Silver` -> `Gold` -> `Diamond`).

### 5. Role-Based Access Control (RBAC)

| Role | Operational Scope |
| :--- | :--- |
| **`Admin`** | Full access: Executive Pulse Dashboard, POS, KDS, Floor Studio, Menu & BOM Recipes, Roastery Inventory, Cash Shift, Payments, Daypart Analytics & CSV Export, CRM, and Staff RBAC |
| **`Cashier`** | Counter POS, KDS, Floor Studio, Cash Shift Open / Petty Cash / Blind Close, Payment Settlement & Thermal Receipts, and Customer Loyalty CRM |
| **`Waiter`** | Floor Studio (table seating, table merge, bus/clear), POS Order Entry, Barista KDS status bumps, and Payment Initiation |

---

## REST API Reference (`/api`)

All JSON responses use `camelCase` serialization. Protected endpoints return JSON `401 Unauthorized` / `403 Forbidden` (no HTML login redirects).

### Authentication & Session
| Method | Endpoint | Roles | Description |
| :--- | :--- | :--- | :--- |
| `POST` | `/api/auth/login` | Anonymous | Authenticate staff credentials and issue `AnRoastery.Auth` cookie |
| `POST` | `/api/auth/logout` | Authenticated | Sign out and clear session cookie |
| `GET` | `/api/auth/me` | Anonymous | Inspect current session profile and assigned roles |

### Executive Pulse, POS Orders & Floor Studio
| Method | Endpoint | Roles | Description |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/dashboard?range=today\|week\|month\|year` | Authenticated | Live Cafe Pulse KPIs, hourly/daily revenue series, top bar performers, KDS queue counts, active drawer cash, and stock alerts |
| `GET` | `/api/orders` | `Admin,Cashier,Waiter` | Recent orders with line-item details and elapsed prep minutes |
| `GET` | `/api/orders/{id}` | `Admin,Cashier,Waiter` | Single ticket detail payload |
| `GET` | `/api/orders/form` | `Admin,Cashier,Waiter` | Bootstrap POS builder (tables, available menu items, loyalty customers) |
| `POST` | `/api/orders` | `Admin,Cashier,Waiter` | Create dine-in or takeaway order (validates BOM stock, applies modifier unit prices & loyalty discounts, broadcasts `orderCreated`) |
| `POST` | `/api/orders/{id}/status` | `Admin,Cashier,Waiter` | Advance KDS ticket (`Processing`, `Ready`, `Completed`, `Cancelled`), trigger BOM stock deduction, and broadcast `orderStatusChanged` |
| `POST` | `/api/orders/{id}/cancel` | `Admin,Cashier,Waiter` | Void order, restock deducted BOM ingredients if already prepared, and release idle table |
| `GET` | `/api/tables` | Authenticated | Spatial floor map state (`available`, `ordering`, `waiting`, `check`), seated timers, and active tab summary |
| `POST` | `/api/tables/{id}/status` | `Admin,Cashier,Waiter` | Update table occupancy status (`Empty`, `Occupied`, `Reserved`) |
| `POST` | `/api/tables/merge` | `Admin,Cashier,Waiter` | Transfer open orders from `sourceTableId` to `targetTableId` and release source table |

### Cash Shift, Payments & Analytics
| Method | Endpoint | Roles | Description |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/shift` | `Admin,Cashier,Waiter` | Active shift state, live tender & expected drawer cash breakdown, plus closed shift history |
| `GET` | `/api/shift/history` | `Admin,Cashier,Waiter` | Recent closed shifts with blind count reconciliation audit |
| `POST` | `/api/shift/open` | `Admin,Cashier` | Open a new cashier shift with `openingFloat` and notes |
| `POST` | `/api/shift/cash-event` | `Admin,Cashier` | Record `in` (paid-in) or `out` (paid-out) petty cash drawer adjustment |
| `POST` | `/api/shift/close` | `Admin,Cashier` | Close active shift, seal tender totals, and compute blind `actualCash` variance |
| `GET` | `/api/payments/ready` | `Admin,Cashier,Waiter` | Queue of `Ready` / `PendingMobilePayment` tickets awaiting settlement |
| `POST` | `/api/payments` | `Admin,Cashier,Waiter` | Settle order via `Cash`, `Card`, or `MobileSim` (returns QR simulation URL when pending) |
| `POST` | `/api/payments/{id}/confirm` | `Admin,Cashier,Waiter` | Confirm or fail a pending simulated mobile payment |
| `POST` | `/api/payments/{id}/simulate-callback` | Anonymous | Webhook callback endpoint invoked by `/pay/sim/{id}` |
| `GET` | `/api/payments/{id}` | `Admin,Cashier,Waiter` | Thermal receipt payload (line items, loyalty points earned, transaction ID) |
| `GET` | `/api/reports/sales` | `Admin` | Date-range revenue, average ticket, 7x8 daypart heatmap matrix, category margin breakdown, and tender split |

### Catalog BOM, Inventory, CRM & Staff RBAC
| Method | Endpoint | Roles | Description |
| :--- | :--- | :--- | :--- |
| `GET` / `POST` | `/api/menu` | `Admin` | List or create specialty menu items with BOM ingredient recipes |
| `GET` / `PUT` / `DELETE` | `/api/menu/{id}` | `Admin` | Inspect, update, or retire/delete a menu item (soft-retires items with historical sales) |
| `GET` | `/api/menu/ingredients` | `Admin` | Ingredient lookup list for the BOM recipe editor |
| `GET` / `POST` | `/api/inventory` | `Admin` | List roastery stock SKUs (with optional `beforeDate` expiry filter) or create new SKU |
| `POST` | `/api/inventory/{id}/stock` | `Admin` | Receive (`add`) or write off (`deduct`) ingredient stock quantities |
| `DELETE` | `/api/inventory/{id}` | `Admin` | Delete unused inventory SKU |
| `GET` / `POST` | `/api/customers` | `Admin,Cashier` | Search loyalty members or register a new member |
| `GET` / `PUT` / `DELETE` | `/api/customers/{id}` | `Admin,Cashier` | View, update, or remove a customer profile |
| `GET` / `POST` | `/api/users` | `Admin` | List staff accounts & roles or provision a new staff login |
| `POST` | `/api/users/{id}/role` | `Admin` | Reassign staff role (`Admin`, `Cashier`, `Waiter`) |

---

## Local Development Setup

### Prerequisites
- **.NET 8 SDK** (`8.0.x`)
- **SQL Server** (LocalDB, SQL Server Express/Developer, or Docker `mcr.microsoft.com/mssql/server:2022-latest`)

### 1. Configure `appsettings.Development.json`
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost,1433;Database=AnRoasteryDb;User Id=sa;Password=YourStrong!Passw0rd;TrustServerCertificate=True;MultipleActiveResultSets=true"
  },
  "Frontend": {
    "Origins": "http://localhost:5173",
    "CrossOriginCookies": false
  }
}
```

### 2. Run Migrations, Auto-Seed & Launch
On startup, `Program.cs` automatically applies pending EF Core migrations (`db.Database.MigrateAsync()`) and seeds sample tables, specialty menu items, BOM recipes, inventory batches, and staff accounts (`SeedData.Initialize`):

```bash
cd CoffeeShop
dotnet restore
dotnet run
```

### Seeded Staff Demo Credentials

| Role | Email | Password |
| :--- | :--- | :--- |
| **Admin** | `newadmin@coffee.com` | `NewAdmin@123` |
| **Cashier** | `cashier@coffee.com` | `Cashier@123` |
| **Waiter / Barista** | `waiter@coffee.com` | `Waiter@123` |

---

## Project Structure

```text
CoffeeShopSolution/
├── .github/workflows/
│   └── master_coffeeshop-huy-api.yml   # CI/CD build & deploy to Azure Web App
├── CoffeeShop.sln
└── CoffeeShop/
    ├── Controllers/
    │   ├── Api/CafeApiController.cs    # Unified REST API controller (/api/*)
    │   └── PaySimController.cs         # Hosted VietQR / MobileSim checkout simulator
    ├── Data/
    │   ├── ApplicationDbContext.cs     # EF Core 8 Identity + Cafe DbContext
    │   ├── Migrations/                 # SQL Server schema history
    │   ├── Repositories/               # Generic & BOM recipe repositories
    │   ├── UnitOfWork/                 # Transactional UnitOfWork implementation
    │   └── SeedData.cs                 # Idempotent demo data & RBAC seeder
    ├── Hubs/
    │   └── KitchenHub.cs               # Real-time SignalR KDS hub (/hubs/kitchen)
    ├── Models/                         # Order, OrderDetail, Table, MenuItem, CashShift, Payment, etc.
    ├── Services/                       # Order, Inventory, Payment, Shift, and Customer services
    └── Program.cs                      # DI, Identity cookie config, CORS, SignalR & auto-migration
```

---

## Production Deployment (Azure App Service)

Pushes to `master` trigger [`.github/workflows/master_coffeeshop-huy-api.yml`](.github/workflows/master_coffeeshop-huy-api.yml), which builds and publishes the Release artifact on `ubuntu-latest` (`.NET 8.x`) and deploys to Azure Web App **`coffeeshop-huy-api`**. When hosting the React SPA on a separate origin (e.g., Vercel / GitHub Pages), set `Frontend__Origins` to the frontend origin and `Frontend__CrossOriginCookies=true` so `SameSite=None; Secure` cookies are issued over HTTPS.