FROM mcr.microsoft.com/dotnet/sdk:10.0 AS modules
WORKDIR /src
COPY Directory.Build.props ./
COPY Modules/ Modules/
FROM modules AS worker-build
COPY Worker/*.cs Worker/Worker.csproj Worker/packages.lock.json Worker/
RUN dotnet restore Worker --locked-mode && dotnet publish Worker --no-restore -c Release -o /out --no-self-contained -p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS worker
WORKDIR /app
COPY --from=worker-build /out .
USER app
ENTRYPOINT ["dotnet", "Worker.dll"]
FROM modules AS build
COPY LogicMapleAPI/*.cs LogicMapleAPI/*.csproj LogicMapleAPI/*.json LogicMapleAPI/
COPY LogicMapleAPI/Controllers/*.cs LogicMapleAPI/Controllers/
RUN dotnet restore LogicMapleAPI --locked-mode && dotnet publish LogicMapleAPI --no-restore -c Release -o /out --no-self-contained -p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
WORKDIR /app
COPY --from=build /out .
RUN mkdir /keys && chown app /keys
USER app
ENTRYPOINT ["dotnet", "LogicMapleAPI.dll"]
