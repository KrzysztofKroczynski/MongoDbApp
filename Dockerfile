# Blazor Server app image. Build context = solution root.
#   docker compose up -d --build      (runs app + sharded MongoDB cluster)

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first (cached layer as long as the project file doesn't change)
COPY ToDoAppMongoDb/ToDoAppMongoDb.csproj ToDoAppMongoDb/
RUN dotnet restore ToDoAppMongoDb/ToDoAppMongoDb.csproj

COPY ToDoAppMongoDb/ ToDoAppMongoDb/
# No --no-restore: the Blazor framework assets (_framework/blazor.web.js) are only wired up when the SDK sees the
# components, so restore must run again with the full source present (packages come from the cached layer above).
RUN dotnet publish ToDoAppMongoDb/ToDoAppMongoDb.csproj -c Release -o /app/publish /p:UseAppHost=false

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# Non-root user provided by the official .NET images
USER $APP_UID
ENTRYPOINT ["dotnet", "ToDoAppMongoDb.dll"]
