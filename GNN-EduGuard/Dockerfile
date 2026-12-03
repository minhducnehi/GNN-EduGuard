# Build from the repository root: docker build -f GNN-EduGuard/Dockerfile .
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
RUN mkdir -p /app/App_Data /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /app /home/app/.aspnet
USER $APP_UID

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY GNN-EduGuard/GNN-EduGuard.csproj GNN-EduGuard/
RUN dotnet restore GNN-EduGuard/GNN-EduGuard.csproj
COPY GNN-EduGuard/ GNN-EduGuard/
# Referenced by the project's EmbeddedResource entry.
COPY ai-service/gnn/models/warning_outcomes.json ai-service/gnn/models/warning_outcomes.json
WORKDIR /src/GNN-EduGuard
RUN dotnet publish GNN-EduGuard.csproj --no-restore \
    -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "GNN-EduGuard.dll"]
