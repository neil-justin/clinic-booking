FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ClinicApi/ClinicApi.csproj src/ClinicApi/
RUN dotnet restore src/ClinicApi/ClinicApi.csproj

COPY src/ClinicApi/ src/ClinicApi/
RUN dotnet publish src/ClinicApi/ClinicApi.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app

COPY --from=build /app .

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ClinicApi.dll"]
