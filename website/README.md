# Peek website

The marketing site for Peek — a static site with no build step. Created by Onyz Studio founder Sameer.

```
website/
  index.html        home page
  privacy.html      privacy policy (mirrors docs/privacy-policy.md)
  styles.css        all styles
  app.js            notch demo, live icon, release version lookup
  assets/           icons, social card, Inter font
  vercel.json       headers and clean URLs for Vercel
```

## Preview locally

```
npx serve website
```

## Deploy on Vercel

The site is deployed from this repository: project `peek`, Root Directory `website`, Framework Preset Other, no build
command and no output directory.

Every push to `main` redeploys the site. The download buttons point at the latest GitHub release
(`Peek-Setup.msi` and `Peek-Portable.exe`); until a release exists the page shows a "first release coming soon" state.
