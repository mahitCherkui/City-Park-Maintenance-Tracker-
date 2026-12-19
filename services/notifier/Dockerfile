# syntax=docker/dockerfile:1.7
FROM golang:1.27-alpine AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY . .
ARG VERSION=dev
RUN --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags "-s -w -X main.version=${VERSION}" -o /out/notifier ./cmd/notifier

FROM gcr.io/distroless/static-debian12:nonroot
# Time zone data for rendering local deadlines in messages.
COPY --from=build /usr/local/go/lib/time/zoneinfo.zip /zoneinfo.zip
ENV ZONEINFO=/zoneinfo.zip
COPY --from=build /out/notifier /notifier
USER nonroot:nonroot
EXPOSE 8082
HEALTHCHECK --interval=15s --timeout=4s --start-period=20s --retries=3 CMD ["/notifier", "-healthcheck"]
ENTRYPOINT ["/notifier"]
