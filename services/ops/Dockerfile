# syntax=docker/dockerfile:1.7
FROM golang:1.27-alpine AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY . .
ARG VERSION=dev
RUN --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags "-s -w -X main.version=${VERSION}" -o /out/parkops-ops ./cmd/parkops-ops

# Runs as the same UID as the API container so it can read the shared data volume.
FROM gcr.io/distroless/static-debian12:nonroot
COPY --from=build /out/parkops-ops /parkops-ops
USER 1654:1654
ENTRYPOINT ["/parkops-ops"]
