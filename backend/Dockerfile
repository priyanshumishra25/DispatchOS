# syntax=docker/dockerfile:1.7
# Multi-stage build for both backend hosts. Targets: `api` and `workers`.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props DispatchOS.sln ./
COPY src/DispatchOS.Domain/DispatchOS.Domain.csproj src/DispatchOS.Domain/
COPY src/DispatchOS.Application/DispatchOS.Application.csproj src/DispatchOS.Application/
COPY src/DispatchOS.Api/DispatchOS.Api.csproj src/DispatchOS.Api/
COPY src/DispatchOS.Workers/DispatchOS.Workers.csproj src/DispatchOS.Workers/
RUN dotnet restore src/DispatchOS.Api/DispatchOS.Api.csproj && dotnet restore src/DispatchOS.Workers/DispatchOS.Workers.csproj
COPY src/ src/
RUN dotnet publish src/DispatchOS.Api/DispatchOS.Api.csproj -c Release -o /out/api --no-restore /p:UseAppHost=false \
 && dotnet publish src/DispatchOS.Workers/DispatchOS.Workers.csproj -c Release -o /out/workers --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS runtime-base
ENV DOTNET_RUNNING_IN_CONTAINER=true DOTNET_gcServer=0 ASPNETCORE_HTTP_PORTS=8080
# The official image ships a non-root `app` user ($APP_UID).
USER $APP_UID
WORKDIR /app

FROM runtime-base AS api
COPY --from=build --chown=$APP_UID /out/api .
EXPOSE 8080
ENTRYPOINT ["dotnet", "DispatchOS.Api.dll"]

FROM runtime-base AS workers
COPY --from=build --chown=$APP_UID /out/workers .
ENTRYPOINT ["dotnet", "DispatchOS.Workers.dll"]
