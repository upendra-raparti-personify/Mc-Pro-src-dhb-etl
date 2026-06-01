# Build stage
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy csproj and restore as distinct layers
COPY src/MCProHistoryMigration.csproj ./
RUN dotnet restore "MCProHistoryMigration.csproj"

# Copy source
COPY src/. .

# Publish
RUN dotnet publish "MCProHistoryMigration.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Configure ASP.NET Core port
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080

# Copy published output
COPY --from=build /app/publish .

# Copy SQL migration scripts (ensures schema scripts are available at runtime)
COPY src/Database/*.sql ./Database/

# Default appsettings can be overridden via environment or mounted volumes
# For Kafka and DB, ensure containers are reachable from this network

ENTRYPOINT ["dotnet", "MCProHistoryMigration.dll"]
