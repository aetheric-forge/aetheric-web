# Build Stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY . .

RUN test -f AethericForge.Web/modules/parallel-you/module.json \
    && test -f AethericForge.Web/modules/library/module.json \
    && test -f AethericForge.Web/modules/archive/module.json \
    && test -f AethericForge.Web/modules/decisions/module.json \
    && test -f AethericForge.Web/modules/external-relations/module.json \
    && test -f AethericForge.Web/modules/world-forge/module.json
RUN --mount=type=cache,id=aetheric-web-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish AethericForge.Web/AethericForge.Web.csproj \
    -c Release \
    -o /app/publish

# Runtime Stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# Private CA trust comes from the deployment at runtime.
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080

EXPOSE 8080

ENTRYPOINT ["dotnet", "AethericForge.Web.dll"]
