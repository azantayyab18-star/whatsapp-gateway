# ---- Build stage ----
FROM golang:1.26-bookworm AS build
WORKDIR /src

COPY whatsapp-engine/go.mod whatsapp-engine/go.sum ./
RUN go mod download

COPY whatsapp-engine/ .
# Pure-Go build: the SQLite driver is modernc.org/sqlite, so no CGO/gcc needed.
RUN CGO_ENABLED=0 GOOS=linux go build -buildvcs=false -trimpath -ldflags="-s -w" -o /out/engine ./cmd/server

# ---- Runtime stage ----
FROM debian:bookworm-slim AS runtime
WORKDIR /app

# ca-certificates: required for the TLS websocket to WhatsApp and for HTTPS
# media downloads. Without it every real connection fails with x509 errors.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /out/engine /app/engine

RUN mkdir -p /data/sessions && chown -R 1000:1000 /data

ENV ENGINE_LISTEN_ADDR=:8081
ENV ENGINE_MODE=real
ENV WHATSAPP_SESSION_DIR=/data/sessions
EXPOSE 8081

USER 1000:1000
ENTRYPOINT ["/app/engine"]
