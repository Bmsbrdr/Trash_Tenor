FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY TrashTenor.Shared/*.csproj TrashTenor.Shared/
COPY TrashTenor.Api/*.csproj TrashTenor.Api/
RUN dotnet restore TrashTenor.Api/TrashTenor.Api.csproj
COPY TrashTenor.Shared/ TrashTenor.Shared/
COPY TrashTenor.Api/ TrashTenor.Api/
RUN dotnet publish TrashTenor.Api -c Release --no-restore -o /app

FROM build AS tests
COPY TrashTenor.Tests/ TrashTenor.Tests/
COPY TrashTenor.sln .
RUN dotnet test TrashTenor.Tests -c Release

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && chown app:app /data
USER app
ENV PORT=8080 ConnectionStrings__Sqlite="Data Source=/data/trash-tenor.db"
EXPOSE 8080
ENTRYPOINT ["dotnet","TrashTenor.Api.dll"]
