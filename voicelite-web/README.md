# VoiceLite Landing Page & Payment System

A simple, production-ready landing page with Stripe payments for VoiceLite.

## Quick Start

### 1. Setup Environment Variables

Copy `.env.example` to `.env.local` and fill in your values:

```bash
cp .env.example .env.local
```

### 2. Install Dependencies

```bash
npm install
```

### 3. Run Development Server

```bash
npm run dev
```

Visit http://localhost:3000

## Deployment to Vercel

### 1. Deploy to Vercel

```bash
vercel --prod
```

### 2. Add Environment Variables in Vercel Dashboard

Go to your Vercel project settings and add:
- `DATABASE_URL`, `DIRECT_DATABASE_URL`
- `STRIPE_SECRET_KEY`
- `STRIPE_WEBHOOK_SECRET`
- `STRIPE_PRO_PRICE_ID`
- `RESEND_API_KEY`, `RESEND_FROM_EMAIL`
- `UPSTASH_REDIS_REST_URL`, `UPSTASH_REDIS_REST_TOKEN` (without them, license validation has no rate limit)
- `ADMIN_SECRET_TOKEN` (needed for the `/api/admin/*` endpoints)
- `NEXT_PUBLIC_APP_URL`
- Optional: `ADMIN_EMAILS`, `NEXT_PUBLIC_GA_MEASUREMENT_ID`

### 3. Setup Stripe Webhook

1. Go to Stripe Dashboard → Webhooks
2. Add endpoint: `https://yourdomain.com/api/webhook`
3. Select these events (the endpoint must receive both):
   - `checkout.session.completed`: creates the license and emails the key
   - `charge.refunded`: cancels the license after a full refund
4. Copy the signing secret to `STRIPE_WEBHOOK_SECRET`

### 4. Turn On the Daily Sales Check (optional)

Once a day GitHub asks the site whether a recent buyer has no license key, and emails you if so. It covers sales of the last 7 days that are more than an hour old. It is off until you do this:

1. Make a new random token of at least 20 characters (letters and digits from a password generator are fine). Do not reuse `ADMIN_SECRET_TOKEN`.
2. Vercel → project → Settings → Environment Variables: add it as `SALES_CHECK_TOKEN` for Production, then redeploy.
3. GitHub → repository → Settings → Secrets and variables → Actions → New repository secret: the same name and value.
4. GitHub → your picture → Settings → Notifications → System → Actions: turn on Email.
5. GitHub → repository → Actions → Sales Check → Run workflow. Open the run: the step "Ask the site" must have run and say "Every recent sale has its license key." If the run is green but that step was skipped, the GitHub secret is missing or misspelled and nothing is being checked.
6. If that run shows the warning "Bounced emails are not checked", `RESEND_API_KEY` may only send. Create a key with full access in Resend, put it in Vercel and redeploy.

GitHub turns off scheduled workflows in a public repository after 60 days without activity. The Actions page then shows a button to turn it on again.

#### When the sales check fails

The workflow log is public, so it does not say which sale it is. To see that, run this in PowerShell with your token:

```powershell
curl.exe -s -H "x-admin-token: YOUR_SALES_CHECK_TOKEN" https://voicelite.app/api/admin/sales-check
```

Search for the `cs_...` ID in the Stripe dashboard to find the buyer. Then, by reason:

- "paid, but no license exists": run `scripts/fix-stripe-webhooks.ts`. It only lists what it would do unless `DRY_RUN=false`.
- "its email was never sent" or "did not arrive": fix the cause, then call `/api/admin/process-payment` with the right email address and that sale's `paymentIntentId` (the `pi_...` ID in Stripe, or the `cs_...` ID for a free promo order). It corrects the address, keeps the same key and sends it again. Do this once for each sale listed.
- No answer, or `"complete": false`: the site, Stripe, Resend or the database did not answer. The Vercel log says which.

The alert repeats once a day until the key is out, and stops when the sale is 7 days old.

### 5. Connect Custom Domain

In Vercel Dashboard → Settings → Domains, add your domain.

## File Structure

```
├── app/
│   ├── page.tsx          # Landing page
│   ├── api/
│   │   ├── checkout/     # Stripe checkout endpoint
│   │   └── webhook/      # Stripe webhook handler
│   └── checkout/         # Payment success and cancel pages
└── lib/
    ├── licenses.ts       # License storage (JSON file)
    └── email.ts          # Email sending with Resend
```

## Testing Payments

Use Stripe test cards:
- Success: `4242 4242 4242 4242`
- Decline: `4000 0000 0000 0002`

## Adding Executables

Place your Windows executables in the `public` folder:
- `public/VoiceLite-Free.exe`
- `public/VoiceLite-Pro.exe`

## License Storage

Currently uses JSON file storage (`data/licenses.json`).
Upgrade to database when you have >100 customers.

## Support

Email: basementhustlellc@gmail.com
