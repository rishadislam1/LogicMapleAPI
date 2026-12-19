FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY Modules/ Modules/
COPY LogicMapleAPI/*.cs LogicMapleAPI/*.csproj LogicMapleAPI/*.json LogicMapleAPI/
COPY LogicMapleAPI/Controllers/*.cs LogicMapleAPI/Controllers/
RUN dotnet restore LogicMapleAPI --locked-mode && dotnet publish LogicMapleAPI --no-restore -c Release -o /out --no-self-contained -p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
WORKDIR /app
COPY --from=build /out .
USER app
ENTRYPOINT ["dotnet", "LogicMapleAPI.dll"]
