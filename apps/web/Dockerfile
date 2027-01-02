# The web application image (ADR-ARCH-068, extending ADR-ARCH-022 to the web application). Build
# context: the repository root, filtered by the root .dockerignore. Built for linux/amd64:
#   docker build --platform linux/amd64 -f apps/web/Dockerfile .
#
# One base image, pinned by digest, for every stage; the tag next to the digest is informative only.
# The session store needs Node.js 24.15 or later (ADR-ARCH-064): the build fails on an older one.
#
# No secret, certificate or Doppler CLI is in this image (ADR-ARCH-022 §8, ADR-ARCH-025): the server
# reads its settings from its environment at run time (src/server/config.ts).

FROM node:24-trixie-slim@sha256:dba4ec110a0d6a2f5c030319586a231e634325e344b80577e25f9cbf303aa6f7 AS base

# The production dependencies, as the lockfile pins them: what the server runs on.
FROM base AS dependencies
RUN node -e 'const v = process.versions.node; const [major, minor] = v.split(".").map(Number); \
  if (major < 24 || (major === 24 && minor < 15)) { console.error(`Node.js ${v}: 24.15 or later is needed (ADR-ARCH-064).`); process.exit(1); } \
  console.log(`Node.js ${v}`);'
# CI keeps pnpm from asking questions. pnpm itself is the version of the root package.json's
# packageManager field, through the base image's Corepack.
ENV CI=true COREPACK_ENABLE_DOWNLOAD_PROMPT=0 NEXT_TELEMETRY_DISABLED=1
RUN corepack enable pnpm
WORKDIR /src
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml .pnpmfile.mjs ./
COPY apps/web/package.json apps/web/
COPY packages/api-client/package.json packages/api-client/
COPY packages/identity-client/package.json packages/identity-client/
RUN pnpm install --prod --frozen-lockfile --filter "@saas-btp/web..."
# This manifest is the final image's: the command that opens the application on a computer is not in it.
RUN cd apps/web && npm pkg delete scripts.preview

# Built on the stage above rather than beside it: pnpm checks every lockfile entry against the
# registry on an install, and two at once would double those requests.
FROM dependencies AS build
RUN pnpm install --frozen-lockfile --filter "@saas-btp/web..."
COPY packages/api-client/ packages/api-client/
COPY packages/identity-client/ packages/identity-client/
COPY apps/web/ apps/web/
# The build cache serves the next build only.
RUN pnpm --filter @saas-btp/web run build && rm -rf apps/web/.next/cache

FROM base AS final

# PORT is the only setting of the port: `next start` and the health check both read it.
ENV NODE_ENV=production NEXT_TELEMETRY_DISABLED=1 PORT=3000

# Nothing is installed in this stage. The workspace keeps its layout, which pnpm's links rely on.
WORKDIR /app
COPY --from=dependencies /src ./
COPY --from=build /src/apps/web/.next apps/web/.next
COPY apps/web/next.config.ts apps/web/healthcheck.mjs apps/web/
# The licences of the fonts the build output holds, which go with every copy of them (ADR-ARCH-092).
COPY apps/web/src/components/fonts/dm-sans-OFL.txt apps/web/src/components/fonts/instrument-sans-OFL.txt apps/web/licences/

# All the server's user may write to: the two caches Next.js fills at run time, and the directory
# where a deployment mounts the volume of the session file (SESSION_DATABASE_PATH, ADR-ARCH-064),
# whose owner a new Docker volume takes.
RUN install -d -o node -g node apps/web/.next/cache apps/web/.next/server/route-cache \
    && install -d -o node -g node -m 0700 /var/lib/saas-btp-web

WORKDIR /app/apps/web
USER node
EXPOSE 3000

# GET /health/ready on 127.0.0.1, exit 0 on a 2xx and 1 otherwise, within the probe's own 4 s, with
# the options of the API image's check (ADR-ARCH-039, ADR-ARCH-068).
# tests/container/healthcheck.test.ts reads this line: keep it on one line.
HEALTHCHECK --interval=5s --timeout=5s --start-period=5s --retries=10 CMD ["node", "/app/apps/web/healthcheck.mjs"]
ENTRYPOINT ["node", "node_modules/next/dist/bin/next", "start", "--hostname", "0.0.0.0"]
