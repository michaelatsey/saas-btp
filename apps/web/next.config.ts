import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  // The repository's root AGENTS.md holds the reviewer's instructions (ADR-ORG-004 section 1): Next.js
  // must not write a nested one for this application (ADR-ARCH-063). `next dev` writes it for its
  // agent rules and for its upgrade reminders; both are turned off.
  agentRules: false,
  experimental: {
    agentUpgrade: false,
  },
  // As create-next-app 16.5.0 generates them: Cache Components, under which a component that reads
  // request-time data calls `connection()` inside `<Suspense>`
  // (src/features/service-status/api-status.tsx), and links that prefetch only a route's static parts
  // (Next.js docs, cacheComponents and partialPrefetching).
  cacheComponents: true,
  partialPrefetching: true,
  // The client packages export TypeScript source; Turbopack transpiles workspace packages by itself,
  // so no `transpilePackages` (Next.js docs, transpilePackages).
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
};

export default nextConfig;
