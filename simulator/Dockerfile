FROM golang:1.26.12-alpine@sha256:4d2cf55d41880773be5cf6ad35fbdd53d3555d44e476a7892594482eac973bbe AS build

WORKDIR /src/simulator
COPY simulator/go.mod simulator/go.sum ./
RUN go mod download
COPY simulator/ ./
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/plantd ./cmd/plantd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/plant-probe ./cmd/plant-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/line-v2-probe ./cmd/line-v2-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/line-v3-probe ./cmd/line-v3-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/postald ./cmd/postald \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/postal-probe ./cmd/postal-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/xrayd ./cmd/xrayd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/xray-v2-probe ./cmd/xray-v2-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/matrixd ./cmd/matrixd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/matrix-probe ./cmd/matrix-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/registrationd ./cmd/registrationd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/registration-probe ./cmd/registration-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/customsd ./cmd/customsd \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/customs-probe ./cmd/customs-probe \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/slice4-coordinator ./cmd/slice4-coordinator \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/slice5-coordinator ./cmd/slice5-coordinator \
    && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/evidence-check ./cmd/evidence-check

FROM scratch

COPY --from=build /out/plantd /plantd
COPY --from=build /out/plant-probe /plant-probe
COPY --from=build /out/line-v2-probe /line-v2-probe
COPY --from=build /out/line-v3-probe /line-v3-probe
COPY --from=build /out/postald /postald
COPY --from=build /out/postal-probe /postal-probe
COPY --from=build /out/xrayd /xrayd
COPY --from=build /out/xray-v2-probe /xray-v2-probe
COPY --from=build /out/matrixd /matrixd
COPY --from=build /out/matrix-probe /matrix-probe
COPY --from=build /out/registrationd /registrationd
COPY --from=build /out/registration-probe /registration-probe
COPY --from=build /out/customsd /customsd
COPY --from=build /out/customs-probe /customs-probe
COPY --from=build /out/slice4-coordinator /slice4-coordinator
COPY --from=build /out/slice5-coordinator /slice5-coordinator
COPY --from=build /out/evidence-check /evidence-check

USER 65532:65532
ENTRYPOINT ["/plantd"]
