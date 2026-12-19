FROM node:22-alpine AS dashboard
WORKDIR /ui
COPY dashboard/package*.json ./
RUN npm ci
COPY dashboard/ ./
RUN npm run build

# ---- Build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY WhatsAppGateway.sln .
COPY src/WhatsAppGateway.Api/WhatsAppGateway.Api.csproj src/WhatsAppGateway.Api/
COPY src/WhatsAppGateway.Application/WhatsAppGateway.Application.csproj src/WhatsAppGateway.Application/
COPY src/WhatsAppGateway.Domain/WhatsAppGateway.Domain.csproj src/WhatsAppGateway.Domain/
COPY src/WhatsAppGateway.Infrastructure/WhatsAppGateway.Infrastructure.csproj src/WhatsAppGateway.Infrastructure/
COPY tests/WhatsAppGateway.UnitTests/WhatsAppGateway.UnitTests.csproj tests/WhatsAppGateway.UnitTests/
COPY tests/WhatsAppGateway.IntegrationTests/WhatsAppGateway.IntegrationTests.csproj tests/WhatsAppGateway.IntegrationTests/

RUN dotnet restore src/WhatsAppGateway.Api/WhatsAppGateway.Api.csproj

COPY src/ src/
COPY --from=dashboard /ui/dist/ src/WhatsAppGateway.Api/wwwroot/

RUN dotnet publish src/WhatsAppGateway.Api/WhatsAppGateway.Api.csproj -c Release -o /app --no-restore

# ---- Runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# The .NET 8+ base images ship a non-root "app" user ($APP_UID). Creating our
# own with UID 1000 fails on the Ubuntu 24.04 base, which already has one.
USER $APP_UID

COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "WhatsAppGateway.Api.dll"]
