FROM mcr.microsoft.com/dotnet/sdk:11.0.100-preview.6 AS build

WORKDIR /src
COPY Directory.Build.props global.json CustomsPostalLogistics.sln ./
COPY src/LineHandling.Contracts/ src/LineHandling.Contracts/
COPY src/LineHandling.Runtime/ src/LineHandling.Runtime/
COPY src/LineHandling.Modbus/ src/LineHandling.Modbus/
COPY src/CenterRuntime.Host/ src/CenterRuntime.Host/
COPY tests/Slice1Acceptance/ tests/Slice1Acceptance/
RUN dotnet publish src/CenterRuntime.Host/CenterRuntime.Host.csproj \
      --configuration Release --output /out/center --no-self-contained \
    && dotnet publish tests/Slice1Acceptance/Slice1Acceptance.csproj \
      --configuration Release --output /out/coordinator --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0-preview.6

WORKDIR /app
COPY --from=build /out/center/ /app/center/
COPY --from=build /out/coordinator/ /app/coordinator/

USER 1654:1654
ENTRYPOINT ["/app/center/CenterRuntime.Host"]
