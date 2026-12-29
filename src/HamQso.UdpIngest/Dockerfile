# F261: udp.hamqso.app, the QSO of the logging programs by UDP (HamQso.UdpIngest). Built by Coolify from this repo
# (application HamQSO_UDPIngest, deploy/udpingest/compose.yaml); build context: the repo root.
FROM mcr.microsoft.com/dotnet/sdk:11.0.100-rc.2-resolute AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/HamQso.Spots.Domain/HamQso.Spots.Domain.csproj src/HamQso.Spots.Domain/
COPY src/HamQso.Spots.Application/HamQso.Spots.Application.csproj src/HamQso.Spots.Application/
COPY src/HamQso.Spots.Infrastructure/HamQso.Spots.Infrastructure.csproj src/HamQso.Spots.Infrastructure/
COPY src/HamQso.UdpIngest/HamQso.UdpIngest.csproj src/HamQso.UdpIngest/
RUN dotnet restore src/HamQso.UdpIngest/HamQso.UdpIngest.csproj
COPY src/HamQso.Spots.Domain/ src/HamQso.Spots.Domain/
COPY src/HamQso.Spots.Application/ src/HamQso.Spots.Application/
COPY src/HamQso.Spots.Infrastructure/ src/HamQso.Spots.Infrastructure/
COPY src/HamQso.UdpIngest/ src/HamQso.UdpIngest/
RUN dotnet publish src/HamQso.UdpIngest/HamQso.UdpIngest.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0-rc.2-alpine3.24
WORKDIR /app
COPY --from=build /app .
# /data: the spool of the QSO still waiting when the server stops (a volume; owned by the app user, so a new named
# volume takes this owner).
RUN mkdir /data && chown "$APP_UID" /data
ENV ASPNETCORE_HTTP_PORTS= \
    Ingest__SpoolPath=/data/spool.jsonl
USER $APP_UID
# UDP 20000-29999 (the personal ports) on the host network; /health on 127.0.0.1:18261 and on Ingest__HealthAddresses (the proxy), never 0.0.0.0.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
  CMD wget -q -O /dev/null http://127.0.0.1:18261/health || exit 1
ENTRYPOINT ["dotnet", "HamQso.UdpIngest.dll"]
