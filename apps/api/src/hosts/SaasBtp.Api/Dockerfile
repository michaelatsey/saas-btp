# The API image (ADR-ARCH-022). Build context: the repository root, filtered by the root
# .dockerignore. Built for linux/amd64:
#   docker build --platform linux/amd64 -f apps/api/src/hosts/SaasBtp.Api/Dockerfile .
#
# Base images are pinned by digest; the tag next to each digest is informative only. A digest
# bump that moves the SDK to another feature band moves the global.json pin in the same pull
# request, or the build stage refuses global.json.

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa AS build
WORKDIR /src

# The files that decide the SDK, the build settings and the package versions come first, so
# that the restore layer is reused while only source code changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY apps/api/src/hosts/SaasBtp.Api/SaasBtp.Api.csproj apps/api/src/hosts/SaasBtp.Api/
COPY apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj apps/api/src/hosts/SaasBtp.Api.HealthProbe/
# Every project in the API's project-reference closure, each by its own folder, never a module's
# or a library's tests/ folder (ADR-ARCH-035 §5): the Access and Site modules, the domain
# building blocks their Domain projects reference, the copied PostgreSQL provider with the other
# libraries it references, for the subject port the host implements (ADR-ARCH-035 §8), and the
# persistence analyzer their Adapters projects reference as an analyzer.
COPY apps/api/src/modules/Access/SaasBtp.Access.Domain/SaasBtp.Access.Domain.csproj apps/api/src/modules/Access/SaasBtp.Access.Domain/
COPY apps/api/src/modules/Access/SaasBtp.Access.Features/SaasBtp.Access.Features.csproj apps/api/src/modules/Access/SaasBtp.Access.Features/
COPY apps/api/src/modules/Access/SaasBtp.Access.Adapters/SaasBtp.Access.Adapters.csproj apps/api/src/modules/Access/SaasBtp.Access.Adapters/
COPY apps/api/src/modules/Site/SaasBtp.Site.Domain/SaasBtp.Site.Domain.csproj apps/api/src/modules/Site/SaasBtp.Site.Domain/
COPY apps/api/src/modules/Site/SaasBtp.Site.Features/SaasBtp.Site.Features.csproj apps/api/src/modules/Site/SaasBtp.Site.Features/
COPY apps/api/src/modules/Site/SaasBtp.Site.Adapters/SaasBtp.Site.Adapters.csproj apps/api/src/modules/Site/SaasBtp.Site.Adapters/
COPY libraries/MicroKit.Domain/src/MicroKit.Domain/MicroKit.Domain.csproj libraries/MicroKit.Domain/src/MicroKit.Domain/
COPY libraries/MicroKit.Result/src/MicroKit.Result/MicroKit.Result.csproj libraries/MicroKit.Result/src/MicroKit.Result/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/MicroKit.Persistence.Abstractions.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence/MicroKit.Persistence.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/MicroKit.Persistence.EntityFrameworkCore.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/MicroKit.Persistence.EntityFrameworkCore.PostgreSql.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/MicroKit.Persistence.Analyzers.csproj libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/
RUN dotnet restore apps/api/src/hosts/SaasBtp.Api/SaasBtp.Api.csproj \
    && dotnet restore apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj

COPY apps/api/src/hosts/SaasBtp.Api/ apps/api/src/hosts/SaasBtp.Api/
COPY apps/api/src/hosts/SaasBtp.Api.HealthProbe/ apps/api/src/hosts/SaasBtp.Api.HealthProbe/
COPY apps/api/src/modules/Access/SaasBtp.Access.Domain/ apps/api/src/modules/Access/SaasBtp.Access.Domain/
COPY apps/api/src/modules/Access/SaasBtp.Access.Features/ apps/api/src/modules/Access/SaasBtp.Access.Features/
COPY apps/api/src/modules/Access/SaasBtp.Access.Adapters/ apps/api/src/modules/Access/SaasBtp.Access.Adapters/
COPY apps/api/src/modules/Site/SaasBtp.Site.Domain/ apps/api/src/modules/Site/SaasBtp.Site.Domain/
COPY apps/api/src/modules/Site/SaasBtp.Site.Features/ apps/api/src/modules/Site/SaasBtp.Site.Features/
COPY apps/api/src/modules/Site/SaasBtp.Site.Adapters/ apps/api/src/modules/Site/SaasBtp.Site.Adapters/
COPY libraries/MicroKit.Domain/src/MicroKit.Domain/ libraries/MicroKit.Domain/src/MicroKit.Domain/
COPY libraries/MicroKit.Result/src/MicroKit.Result/ libraries/MicroKit.Result/src/MicroKit.Result/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.Abstractions/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence/ libraries/MicroKit.Persistence/src/MicroKit.Persistence/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/
COPY libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/ libraries/MicroKit.Persistence/src/MicroKit.Persistence.Analyzers/

# The OpenAPI document is checked by CI (ADR-ARCH-018) and not used by the image: generating it
# would start the application during the image build.
RUN dotnet publish apps/api/src/hosts/SaasBtp.Api/SaasBtp.Api.csproj \
    -c Release --no-restore -o /app -p:OpenApiGenerateDocumentsOnBuild=false

# The readiness probe of the HEALTHCHECK below, published apart from the API so that its files
# never mix with the host's (ADR-ARCH-039).
RUN dotnet publish apps/api/src/hosts/SaasBtp.Api.HealthProbe/SaasBtp.Api.HealthProbe.csproj \
    -c Release --no-restore -o /probe

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS final

# Nothing is installed in this stage: the image holds the base image, the API and the probe,
# and its build downloads nothing beyond the base images and NuGet (ADR-ARCH-039).
WORKDIR /app
COPY --from=build /app .
COPY --from=build /probe /probe

# The base image creates the non-root user "app" and sets APP_UID to its id; it listens on
# ASPNETCORE_HTTP_PORTS, 8080.
USER $APP_UID
EXPOSE 8080

# The health check runs the probe on the .NET runtime the image already holds: GET
# /health/ready, which runs the database readiness check, on 127.0.0.1 at the first port of
# ASPNETCORE_HTTP_PORTS, exit 0 on a 2xx and 1 otherwise (ADR-ARCH-039). It keeps the endpoint
# and the timing of the check Coolify ran with curl on staging. The probe gives up after 4 s:
# after the API's own 3 s database check, so that its 503 is reported whenever that check ends
# on time, and inside the 5 s timeout here.
# SaasBtp.Api.HealthProbe.Tests reads this line: keep it on one line. Coolify does not read it
# for a Docker Image application; its dashboard check runs the same command (ADR-ARCH-039).
HEALTHCHECK --interval=5s --timeout=5s --start-period=5s --retries=10 CMD ["dotnet", "/probe/SaasBtp.Api.HealthProbe.dll"]
ENTRYPOINT ["dotnet", "SaasBtp.Api.dll"]
