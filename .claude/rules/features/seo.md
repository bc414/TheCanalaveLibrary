---
paths:
  - TheCanalaveLibrary.Core/Seo/**
  - TheCanalaveLibrary.Server/Seo/**
  - TheCanalaveLibrary.Server/Export/**
  - TheCanalaveLibrary.SharedUI/Seo/**
  - TheCanalaveLibrary.Server/**/Program.cs
  - TheCanalaveLibrary.Client/**/Program.cs
  - AppHost/**
  - TheCanalaveLibrary.SharedUI/BlogPosts/**
  - TheCanalaveLibrary.SharedUI/Chapters/**
  - TheCanalaveLibrary.SharedUI/ContentGate/**
  - TheCanalaveLibrary.SharedUI/Groups/**
  - TheCanalaveLibrary.SharedUI/Home/**
  - TheCanalaveLibrary.SharedUI/Profiles/**
  - TheCanalaveLibrary.SharedUI/Series/**
  - TheCanalaveLibrary.SharedUI/Stories/**
---

# SEO and social meta tags

Why absolute public URLs come from configured bases, and why the image base is its own setting.

## Why configured base URLs, not `NavigationManager.BaseUri`

- the deployment target is Cloudflare in front of DigitalOcean droplets, heading toward N≥2. Cloudflare is a reverse proxy — request-derived URLs depend on `ForwardedHeaders` middleware reading `X-Forwarded-Proto`/`X-Forwarded-Host` correctly, or an internal `http://`/droplet-host leaks into `og:image` and crawlers silently reject the card (they do not retry or fall back). `og:url`/`og:image` are meant to be the one canonical public address of a resource, not whatever host happened to serve a given request (droplet IP, health-check host, staging). Under N≥2 the public base is the same canonical domain on every droplet by construction, so a single config value is inherently correct under horizontal scaling in a way request-derivation is not. (chosen 2026-07-11)

## Why the image base is a separate setting from day one, even though it equals the site base today

- The intent is to eventually move to **direct browser-to-R2** image serving (a public R2 bucket behind a Cloudflare custom domain, e.g. `cdn.thecanalavelibrary.com`), which offloads image bytes from the app entirely. Wiring `ImageStorage:PublicBaseUrl` as its own setting now — rather than hardcoding `AbsoluteImageUrl` to reuse the site base — means that future switch is a **config change only** for `og:image`; no call site changes, because callers already go through `IPublicUrlProvider.AbsoluteImageUrl`. (chosen 2026-07-11)
