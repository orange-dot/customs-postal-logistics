FROM mcr.microsoft.com/dotnet/sdk:11.0.100-preview.7-alpine3.24@sha256:186cbf87f5b66f2e4ff937b6a3cd420b005356e940eacd5c420fc30308c49c46 AS build

RUN apk add --no-cache --upgrade libcrypto3=3.5.8-r0 libssl3=3.5.8-r0

WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json CustomsPostalLogistics.sln ./
COPY .config/ .config/
COPY src/Shared.Contracts/ src/Shared.Contracts/
COPY src/LineHandling.Contracts/ src/LineHandling.Contracts/
COPY src/LineHandling.Runtime/ src/LineHandling.Runtime/
COPY src/LineHandling.Modbus/ src/LineHandling.Modbus/
COPY src/Xray.Contracts/ src/Xray.Contracts/
COPY src/Xray.Runtime/ src/Xray.Runtime/
COPY src/Xray.Serial/ src/Xray.Serial/
COPY src/Xray.MatrixTcp/ src/Xray.MatrixTcp/
COPY src/PostalSorting.Contracts/ src/PostalSorting.Contracts/
COPY src/PostalSorting.Runtime/ src/PostalSorting.Runtime/
COPY src/PostalSorting.Tcp/ src/PostalSorting.Tcp/
COPY src/CenterRuntime.Postgres/ src/CenterRuntime.Postgres/
COPY src/CenterRuntime.DatabaseMigrator/ src/CenterRuntime.DatabaseMigrator/
COPY src/CenterRuntime.Host/ src/CenterRuntime.Host/
COPY tests/Slice1Acceptance/ tests/Slice1Acceptance/
COPY tests/PostgresIntegrationChecks/ tests/PostgresIntegrationChecks/
RUN dotnet publish src/CenterRuntime.Host/CenterRuntime.Host.csproj \
      --configuration Release --output /out/center --no-self-contained \
    && dotnet publish src/CenterRuntime.DatabaseMigrator/CenterRuntime.DatabaseMigrator.csproj \
      --configuration Release --output /out/migrator --no-self-contained \
    && dotnet publish tests/Slice1Acceptance/Slice1Acceptance.csproj \
      --configuration Release --output /out/coordinator --no-self-contained \
    && dotnet publish tests/PostgresIntegrationChecks/PostgresIntegrationChecks.csproj \
      --configuration Release --output /out/postgres-check --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0-preview.7-alpine3.24@sha256:994a3d79e5e49277adb008b6272a3b90dd2b7c2e9709e62c9d70738df3bbcc06

RUN apk add --no-cache --upgrade libcrypto3=3.5.8-r0 libssl3=3.5.8-r0

WORKDIR /app
COPY --from=build /out/center/ /app/center/
COPY --from=build /out/migrator/ /app/migrator/
COPY --from=build /out/coordinator/ /app/coordinator/
COPY --from=build /out/postgres-check/ /app/postgres-check/

USER 1654:1654
ENTRYPOINT ["/app/center/CenterRuntime.Host"]
