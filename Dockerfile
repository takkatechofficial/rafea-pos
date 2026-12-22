FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore Rafea.sln
RUN dotnet publish src/Rafea.Api/Rafea.Api.csproj -c Release -o /app/api --no-restore
RUN dotnet publish src/Rafea.Web/Rafea.Web.csproj -c Release -o /app/Rafea.Web/bin/Release/net8.0/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app/api
COPY --from=build /app/api .
COPY --from=build /app/Rafea.Web/bin/Release/net8.0/publish /app/Rafea.Web/bin/Release/net8.0/publish
COPY --from=build /src/seed /app/seed
ENV ASPNETCORE_ENVIRONMENT=Production
ENV Seed__Directory=/app/seed/rafea-seed
ENV Seed__EnableDemoUsers=true
EXPOSE 8080
CMD sh -c "ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080} dotnet Rafea.Api.dll"
