ARG BUILD_FROM
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build-env
WORKDIR /app
COPY src/ ./lotus2mqtt/
RUN dotnet publish -c Release -o out -r linux-musl-x64 --sc lotus2mqtt/lotus2mqtt.csproj

FROM ${BUILD_FROM}
RUN apk add --no-cache libstdc++ libgcc icu-libs jq
WORKDIR /app
COPY --from=build-env /app/out .
COPY run.sh /run.sh
RUN chmod a+x /run.sh
CMD [ "/run.sh" ]
