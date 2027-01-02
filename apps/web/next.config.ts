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
  // No search engine indexes the application, whatever the answer and the environment (ADR-ARCH-087): the
  // public site is another application (ADR-ARCH-059). No robots.txt that forbids crawling: a crawler must
  // read this header.
  headers: () => [{ source: "/:path*", headers: [{ key: "X-Robots-Tag", value: "noindex" }] }],
  // The entrances that have no page of their own (ADR-ARCH-098 section 5): 307, since a page may take their place.
  // No former address is there: it answers 404.
  redirects: () => [
    { source: "/companies", destination: "/account/companies", permanent: false },
    { source: "/account", destination: "/account/profile", permanent: false },
    { source: "/companies/:companyId/safety", destination: "/companies/:companyId/safety/constats", permanent: false },
    { source: "/companies/:companyId/settings", destination: "/companies/:companyId/settings/information", permanent: false },
  ],
  // The command that opens the application on a computer (scripts/preview.mjs) alone sets WEB_PREVIEW: it builds apart, so
  // that the build that the screen tests serve stays whole while it runs. Next.js writes the types of a build directory
  // into a tsconfig.json, but not into one that extends another.
  ...(process.env.WEB_PREVIEW === "1" && { distDir: ".next-preview", typescript: { tsconfigPath: "tsconfig.preview.json" } }),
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
