FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Analyze/Analyze.csproj src/Analyze/
RUN dotnet restore src/Analyze/Analyze.csproj
COPY src/Analyze/ src/Analyze/
RUN dotnet publish src/Analyze/Analyze.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Analyze.dll"]
