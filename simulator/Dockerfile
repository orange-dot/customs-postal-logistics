FROM golang:1.26.5-alpine AS build

WORKDIR /src/simulator
COPY simulator/go.mod simulator/go.sum ./
RUN go mod download
COPY simulator/ ./
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/plantd ./cmd/plantd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/plant-probe ./cmd/plant-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/evidence-check ./cmd/evidence-check

FROM scratch

COPY --from=build /out/plantd /plantd
COPY --from=build /out/plant-probe /plant-probe
COPY --from=build /out/evidence-check /evidence-check

USER 65532:65532
ENTRYPOINT ["/plantd"]
