// `next` declares @playwright/test as an optional peer, for its experimental test mode, which
// apps/web does not use. pnpm fills that peer from the workspace, so Playwright, a test tool, entered
// the production installation of apps/web and its image (ADR-ARCH-070). `overrides` cannot remove it in
// pnpm 11.9.0: it leaves the peer's peerDependenciesMeta entry, which is enough to resolve it.
//
// pnpm records this file's checksum in pnpm-lock.yaml and refuses a frozen installation without it:
// apps/web/Dockerfile copies it, and the root .dockerignore lets it in. After a change here, run
// `pnpm install` and commit both files.
export const hooks = {
  readPackage(pkg) {
    if (pkg.name === "next") {
      delete pkg.peerDependencies?.["@playwright/test"];
      delete pkg.peerDependenciesMeta?.["@playwright/test"];
    }
    return pkg;
  },
};
