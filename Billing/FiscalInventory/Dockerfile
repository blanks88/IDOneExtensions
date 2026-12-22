# syntax=docker/dockerfile:1.10
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY NuGet.Config .
COPY Billing/FiscalInventory Billing/FiscalInventory
RUN --mount=type=secret,id=GITHUB_PACKAGES_USER,env=GITHUB_PACKAGES_USER,required=true \
    --mount=type=secret,id=GITHUB_PACKAGES_TOKEN,env=GITHUB_PACKAGES_TOKEN,required=true \
    dotnet restore Billing/FiscalInventory/Billing.FiscalInventory.Host -a "$TARGETARCH"
RUN dotnet publish Billing/FiscalInventory/Billing.FiscalInventory.Host -c Release -a "$TARGETARCH" --no-restore -p:UseAppHost=false --self-contained false -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ .
USER $APP_UID
ENTRYPOINT ["dotnet", "/app/Billing.FiscalInventory.Host.dll"]
