FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY Billing/SatReconciliation/ .
RUN dotnet publish SatReconciliation.csproj -c Release -a $TARGETARCH --self-contained false -p:UseAppHost=false -o /out
FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /out .
COPY --chmod=755 Billing/SatReconciliation/run-sat-reconciliation.sh /app/bin/run-sat-reconciliation
USER $APP_UID
CMD ["/app/bin/run-sat-reconciliation"]
