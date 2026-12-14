# 11-OL QR

The code behind [qr.11-ol.com](https://qr.11-ol.com), a QR code generator. The code is view-only; see [LICENSE](LICENSE).

Built with an Angular front end and an ASP.NET Core (.NET 10) API that generates QR codes with [QRCoder](https://github.com/codebude/QRCoder).

```
api/   ASP.NET Core minimal API  (http://localhost:5022)
web/   Angular app               (http://localhost:4200, proxies /api to the API)
```

## Run locally

Terminal 1 (API):

    cd api
    $env:ASPNETCORE_ENVIRONMENT = "Development"   # PowerShell; sets the local card-link address (see Settings)
    dotnet run --no-launch-profile --urls http://localhost:5022

Terminal 2 (web):

    cd web
    npm install
    npx ng serve

Open http://localhost:4200.

## API

`GET /api/qr`

| Param | Default | Notes |
|-------|---------|-------|
| `text` | required | up to 1500 characters |
| `format` | `png` | `png` or `svg` |
| `size` | `10` | pixels per module, 2-40 |
| `width` | none | target width in pixels, 64-4096; wins over `size`. The real width is returned in the `X-Qr-Width` header |
| `dark` / `light` | `000000` / `FFFFFF` | 6-digit hex, no `#` |
| `ecc` | `M` | error correction: `L`, `M`, `Q`, `H` |
| `download` | `false` | `true` sends a download header |

### Logo in the middle

`POST /api/qr` takes the same fields as a `multipart/form-data` form, plus:

| Field | Default | Notes |
|-------|---------|-------|
| `logo` | none | PNG, JPG or SVG file, up to 1 MB. Checked by content, not file name. |
| `logoSize` | `18` | percent of the code width, 10-22 |
| `logoBackground` | `true` | plain backing in the light colour behind the logo |

- With a logo, error correction is raised to at least `Q` (and `H` above 15%) so the code still scans. The effective level is returned in the `X-Qr-Ecc` header.
- SVG logos need `format=svg` (a PNG code cannot embed a vector logo here). PNG and JPG logos work with both formats.
- Logos are processed in memory and never stored. Rasters are decoded and re-encoded as PNG; an SVG logo is embedded as an inert image, never as inline markup, and SVGs with a DOCTYPE or external references are refused.
- PNG logos are drawn with SkiaSharp (works on Windows and Linux); SVG output uses QRCoder's built-in logo support.

`GET /api/health` returns `{"status":"ok"}`.

Invalid input returns HTTP 400 with `{ "error": "..." }`.

## Before going public

- Pick hosting (e.g. Azure Static Web Apps for `web/` + App Service or Container Apps for `api/`).
- Set `AllowedOrigins` in the API config if the front end is on a different origin.
- Consider rate limiting on `/api/qr`.

## Tests

Every pull request runs the same checks in GitHub Actions (build, API tests, web tests). To run them locally:

```powershell
dotnet test tests/QrCode.Tests/QrCode.Tests.csproj      # API tests
cd web
npm ci
npx ng test --no-watch              # web tests
```

The API tests cover input validation, PNG and SVG output, colors and the download header. The web tests cover the live preview and the light/dark toggle.

## License

**View-only, all rights reserved.** The code is public so you can read it. Running, using, copying, changing or distributing it needs written permission from 11-OL; open an issue on this repository to buy a license. See [LICENSE](LICENSE). This is not an open-source license.

## Name and logo

The license above covers the code only. The 11-OL name and logo are not licensed with it: you may not use them to name or promote your own product or service. Saying where the code came from ("based on 11-OL QR") is fine.

## eCards

The same app also makes **business cards** and four **greeting cards** (Birthday, Anniversary, Get well soon, Congratulations). A creator fills in a template, sees the exact card, publishes it, and gets:

- a **card link** (`/c/{id}`) and a **QR code** for it (PNG or SVG, with the same size presets as the QR tool, and an option to put a business card's logo in the middle),
- a private **manage link** (`/manage/{id}#{token}`), the only way to delete the card. It is shown once and is not stored (only a SHA-256 hash is). It sits after the `#`, so browsers never send it to the server.

Recipients open the link: they see the card, can tap to call or email, and business cards have a **Save contact** (vCard) button. Cards stay online until the creator deletes them. There are no accounts.

| Route | What it is |
|-------|-----------|
| `/cards` | choose a template |
| `/cards/new/:kind` | fill in the card with a live preview, then publish |
| `/cards/published/:id` | link, QR code and manage link (kept in the tab's sessionStorage so a refresh doesn't lose the token) |
| `/c/:id` | the public card |
| `/manage/:id#token` | delete the card |

### Card API

| Endpoint | Notes |
|----------|-------|
| `POST /api/cards` | multipart form: `kind` (`business`, `birthday`, `anniversary`, `getwell`, `congrats`), business: `name` (required), `title`, `phone`, `email`, `website`, `photo`, `logo`; greeting: `message` (required), `toName`, `fromName`. Returns 201 `{ id, url, manageToken }` |
| `GET /api/cards/{id}` | card fields and `hasPhoto` / `hasLogo`; never the token |
| `GET /api/cards/{id}/photo`, `/logo` | the stored image |
| `GET /api/cards/{id}/contact.vcf` | vCard, business cards only |
| `GET /api/cards/{id}/qr` | QR code for the card page; same `format`, `width`, `dark`, `light`, `ecc`, `download` options as `/api/qr`, plus `withLogo=true` to put the card's logo in the middle |
| `DELETE /api/cards/{id}` | header `X-Manage-Token`; 204, or 404 (wrong token, no token and unknown card look identical) |
| `POST /api/cards/{id}/report` | form field `reason` (1-300 characters) |

Limits: name, title 80 characters; email 120; website 200; phone 30; to/from 60; message 500 (counted as people see them, so one emoji is one character). Photos and logos are PNG or JPG only (no SVG), up to 1 MB and 16 megapixels; photos are resized to 600 px and logos to 400 px, and every image is re-encoded, which strips anything hidden in it. Websites must be `http`/`https`; text is only ever shown as text, never as HTML, and control and direction-override characters are dropped. `POST /api/cards` accepts at most about 2.5 MB. Photos in portrait/landscape EXIF orientation are turned upright.

All card responses carry `X-Robots-Tag: noindex, nofollow` and `Referrer-Policy: no-referrer`, and the card pages set `noindex`.

### Settings (`api/appsettings.json` or environment)

| Key | Default | Notes |
|-----|---------|-------|
| `ConnectionStrings:Cards` | `Data Source=cards.db` | SQLite file for now; the database is created on startup. Azure SQL is a later provider swap |
| `PublicBaseUrl` | `http://localhost:4200` in Development only | the address encoded in a card's QR code. **Required** outside Development: the API refuses to start unless it is a real, non-localhost address (a printed QR code can't be fixed later) |
| `RateLimits:CreatePerHour` / `DeletePerHour` / `ReportPerHour` | 10 / 20 / 10 | per client address. IPv6 callers are grouped by /64. Behind a proxy or Azure App Service, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (and restrict trusted proxies) so the real client address is used |

### Before launch

- Rate limiting for the public QR image endpoints (`/api/qr`) is still open.
- Set `PublicBaseUrl`, turn on forwarded headers, and move to a real database.
- A review process for reported cards (reports are stored in the `Reports` table; nothing reads them yet).
