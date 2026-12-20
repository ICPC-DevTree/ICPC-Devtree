FROM mcr.microsoft.com/dotnet/sdk:8.0.416 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/DevTree.Api/DevTree.Api.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0.22
WORKDIR /app
COPY --from=build /out .
RUN mkdir /keys && chown app /keys
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "DevTree.Api.dll"]
