# Build context: repository root (see compose.yaml).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
COPY tools/ tools/
COPY samples/demo-estate/mappings/ samples/demo-estate/mappings/
RUN dotnet restore src/Bindex.Worker/Bindex.Worker.csproj
RUN dotnet publish src/Bindex.Worker/Bindex.Worker.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:11.0 AS runtime
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "Bindex.Worker.dll"]
