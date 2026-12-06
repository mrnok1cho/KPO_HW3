FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Store/Store.csproj src/Store/
RUN dotnet restore src/Store/Store.csproj
COPY src/Store/ src/Store/
RUN dotnet publish src/Store/Store.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Store.dll"]
