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

### 4. Connect Custom Domain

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
