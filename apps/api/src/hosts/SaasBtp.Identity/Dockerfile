# The identity host image (ADR-ARCH-065, extending ADR-ARCH-022 to the identity host). Build
# context: the repository root, filtered by the root .dockerignore. Built for linux/amd64:
#   docker build --platform linux/amd64 -f apps/api/src/hosts/SaasBtp.Identity/Dockerfile .
#
# Base images are pinned by digest, the same digests as the API image's; the tag next to each
# digest is informative only. The SDK digest is also written in the API's and the runner's
# Dockerfiles, the aspnet digest in the API's: bump each in all of them at once. A digest bump that
# moves the SDK to another feature band moves the global.json pin in the same pull request, or the
# build stage refuses global.json.
#
# No secret, certificate or Doppler CLI is in this image (ADR-ARCH-022 §8, ADR-ARCH-025,
# ADR-ARCH-044): the host reads its certificates and secrets from its environment at run time.

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa AS build
WORKDIR /src

# The files that decide the SDK, the build settings and the package versions come first, so
# that the restore layer is reused while only source code changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY apps/api/src/hosts/SaasBtp.Identity/SaasBtp.Identity.csproj apps/api/src/hosts/SaasBtp.Identity/
COPY apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj apps/api/src/hosts/SaasBtp.Api.HealthProbe/
# Every project in the identity host's project-reference closure, each by its own folder, never a
# module's or a library's tests/ folder (ADR-ARCH-035 §5): the Identity module, the only module
# this host calls (ADR-ARCH-058), the domain building blocks its Domain project references, the
# copied PostgreSQL provider with the other libraries it references, and the persistence analyzer
# its Adapters project references as an analyzer.
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Domain/SaasBtp.Identity.Domain.csproj apps/api/src/modules/Identity/SaasBtp.Identity.Domain/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Features/SaasBtp.Identity.Features.csproj apps/api/src/modules/Identity/SaasBtp.Identity.Features/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SaasBtp.Identity.Adapters.csproj apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Pages/SaasBtp.Identity.Pages.csproj apps/api/src/modules/Identity/SaasBtp.Identity.Pages/
COPY libraries/MicroKit.Domain/src/MicroKit.Domain/MicroKit.Domain.csproj libraries/MicroKit.Domain/src/MicroKit.Domain/
COPY libraries/MicroKit.Result/src/MicroKit.Result/MicroKit.Result.csproj libraries/MicroKit.Result/src/MicroKit.Result/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/MicroKit.Persistence.Abstractions.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence/MicroKit.Persistence.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/MicroKit.Persistence.EntityFrameworkCore.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/MicroKit.Persistence.EntityFrameworkCore.PostgreSql.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/MicroKit.Persistence.Analyzers.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/
RUN dotnet restore apps/api/src/hosts/SaasBtp.Identity/SaasBtp.Identity.csproj \
    && dotnet restore apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj

COPY apps/api/src/hosts/SaasBtp.Identity/ apps/api/src/hosts/SaasBtp.Identity/
COPY apps/api/src/hosts/SaasBtp.Api.HealthProbe/ apps/api/src/hosts/SaasBtp.Api.HealthProbe/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Domain/ apps/api/src/modules/Identity/SaasBtp.Identity.Domain/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Features/ apps/api/src/modules/Identity/SaasBtp.Identity.Features/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/ apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/
COPY apps/api/src/modules/Identity/SaasBtp.Identity.Pages/ apps/api/src/modules/Identity/SaasBtp.Identity.Pages/
COPY libraries/MicroKit.Domain/src/MicroKit.Domain/ libraries/MicroKit.Domain/src/MicroKit.Domain/
COPY libraries/MicroKit.Result/src/MicroKit.Result/ libraries/MicroKit.Result/src/MicroKit.Result/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence/ libraries/MicroKit.Persistence/src/MicroKit.Persistence/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/

# The OpenAPI document is checked by CI (ADR-ARCH-018, ADR-ARCH-057 decision 9) and not used by
# the image: generating it would start the host during the image build.
RUN dotnet publish apps/api/src/hosts/SaasBtp.Identity/SaasBtp.Identity.csproj \
    -c Release --no-restore -o /app -p:OpenApiGenerateDocumentsOnBuild=false

# The API's readiness probe, unchanged: it requests /health/ready on the loopback port and names
# no host (ADR-ARCH-065). Published apart from the host so that its files never mix with the
# host's (ADR-ARCH-039).
RUN dotnet publish apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj \
    -c Release --no-restore -o /probe

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS final

# Nothing is installed in this stage: the image holds the base image, the identity host and the
# probe, and its build downloads nothing beyond the base images and NuGet (ADR-ARCH-039).
WORKDIR /app
COPY --from=build /app .
COPY --from=build /probe /probe

# The base image creates the non-root user "app" and sets APP_UID to its id; it listens on
# ASPNETCORE_HTTP_PORTS, 8080, the only setting of the host's HTTP endpoint (ADR-ARCH-039 §3,
# extended by ADR-ARCH-065).
USER $APP_UID
EXPOSE 8080

# The health check runs the probe on the .NET runtime the image already holds: GET
# /health/ready on 127.0.0.1 at the first port of ASPNETCORE_HTTP_PORTS, exit 0 on a 2xx and 1
# otherwise, with the API image's options (ADR-ARCH-039, ADR-ARCH-065). The host's readiness runs
# its database check (3 s) and checks that wait on nothing; the probe's 4 s cover the whole
# request, so a failing check ends with the host's 503 or the probe's own timeout, both unhealthy,
# inside the 5 s timeout here.
# SaasBtp.Api.HealthProbe.Tests reads this line: keep it on one line.
HEALTHCHECK --interval=5s --timeout=5s --start-period=5s --retries=10 CMD ["dotnet", "/probe/SaasBtp.Api.HealthProbe.dll"]
ENTRYPOINT ["dotnet", "SaasBtp.Identity.dll"]
