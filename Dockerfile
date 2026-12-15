# ==============================================================================
# Xball ASP.NET Core 10 Multi-stage Dockerfile
# ==============================================================================

# Stage 1: Build & Publish
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Copy solution and project files first for fast caching
COPY AloBall.sln .
COPY AloBall.Web/AloBall.Web.csproj AloBall.Web/
COPY AloBall.Tests/AloBall.Tests.csproj AloBall.Tests/
RUN dotnet restore AloBall.sln

# Copy remaining source code
COPY . .

# Publish Release
WORKDIR /source/AloBall.Web
RUN dotnet publish -c Release -o /app/publish --no-restore

# Stage 2: Runtime Environment (Hardened non-root least-privilege container)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
RUN mkdir -p /app/wwwroot/uploads /tmp/AloBall-DataProtection-Keys \
    && chown -R $APP_UID:$APP_UID /app/wwwroot/uploads /tmp/AloBall-DataProtection-Keys \
    && chmod -R 755 /app \
    && chmod -R 750 /app/wwwroot/uploads /tmp/AloBall-DataProtection-Keys

USER $APP_UID

# Default container ports (Vercel routes to $PORT or 8080)
EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080

ENTRYPOINT ["dotnet", "AloBall.Web.dll"]
