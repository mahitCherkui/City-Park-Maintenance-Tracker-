# syntax=docker/dockerfile:1.7
# Build context: repository root (needs Directory.*.props and global.json).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ParkOps.Api/ParkOps.Api.csproj src/ParkOps.Api/
COPY src/ParkOps.Ops/ParkOps.Ops.csproj src/ParkOps.Ops/
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet restore src/ParkOps.Api/ParkOps.Api.csproj
COPY src/ParkOps.Api/ src/ParkOps.Api/
COPY src/ParkOps.Ops/ src/ParkOps.Ops/
ARG VERSION=dev
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish src/ParkOps.Api/ParkOps.Api.csproj -c Release -o /app --no-restore \
      /p:InformationalVersion=${VERSION} /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG VERSION=dev
ARG COMMIT=local
LABEL org.opencontainers.image.title="parkops-api" \
      org.opencontainers.image.source="https://github.com/mahitCherkui/City-Park-Maintenance-Tracker-" \
      org.opencontainers.image.revision="${COMMIT}"
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0 \
    App__Version=${VERSION} \
    App__Commit=${COMMIT}
WORKDIR /app
RUN mkdir -p /data && chown "$APP_UID" /data
COPY --from=build /app ./
USER $APP_UID
VOLUME ["/data"]
EXPOSE 8080
ENTRYPOINT ["dotnet", "ParkOps.Api.dll"]
