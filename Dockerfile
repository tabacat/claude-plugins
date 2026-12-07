FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Aiflow.Server/Aiflow.Server.csproj src/Aiflow.Server/
RUN dotnet restore src/Aiflow.Server/Aiflow.Server.csproj

COPY src/ src/
COPY vendor/aiflow-plugin/ui.html vendor/aiflow-plugin/ui.html
COPY vendor/aiflow-plugin/web/ vendor/aiflow-plugin/web/
RUN dotnet publish src/Aiflow.Server/Aiflow.Server.csproj -c Release --no-restore -o /app

# The chiseled image has no shell: create /data here and copy it with the app user (UID 1654) as the owner,
# so a fresh named volume mounted on /data is writable.
RUN mkdir -p /data/keys

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app .
COPY --from=build --chown=1654:1654 /data /data

ENV ASPNETCORE_URLS=http://+:8080 \
    Aiflow__DataDir=/data

USER 1654
EXPOSE 8080
VOLUME /data
ENTRYPOINT ["dotnet", "Aiflow.Server.dll"]
