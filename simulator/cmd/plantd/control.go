package main

import (
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"sync/atomic"

	"customs-postal-logistics/simulator/internal/plant"
	"customs-postal-logistics/simulator/internal/spec"
)

type controlHandler struct {
	engine          *plant.Engine
	dropConnections func()
	ready           atomic.Bool
	sequence        atomic.Uint64
}

type controlRequest struct {
	Kind       string      `json:"kind"`
	DurationMS *int64      `json:"durationMs,omitempty"`
	BoolValue  *bool       `json:"boolValue,omitempty"`
	Item       *spec.Item  `json:"item,omitempty"`
	Fault      *spec.Fault `json:"fault,omitempty"`
}

func newControlHandler(engine *plant.Engine, dropConnections func()) *controlHandler {
	return &controlHandler{engine: engine, dropConnections: dropConnections}
}

func (handler *controlHandler) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		writeJSON(response, http.StatusOK, map[string]any{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		if !handler.ready.Load() {
			writeJSON(response, http.StatusServiceUnavailable, map[string]any{"status": "starting"})
			return
		}
		writeJSON(response, http.StatusOK, map[string]any{"status": "ready", "state": handler.engine.Snapshot()})
	case request.Method == http.MethodPost && request.URL.Path == "/v1/actions":
		handler.action(response, request)
	default:
		http.NotFound(response, request)
	}
}

func (handler *controlHandler) action(response http.ResponseWriter, request *http.Request) {
	request.Body = http.MaxBytesReader(response, request.Body, 64*1024)
	decoder := json.NewDecoder(request.Body)
	decoder.DisallowUnknownFields()
	var input controlRequest
	if err := decoder.Decode(&input); err != nil {
		writeJSON(response, http.StatusBadRequest, map[string]any{"error": err.Error()})
		return
	}
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		writeJSON(response, http.StatusBadRequest, map[string]any{"error": "request must contain one JSON value"})
		return
	}
	correlationID := request.Header.Get("X-Correlation-ID")
	if correlationID == "" {
		correlationID = fmt.Sprintf("control-%06d", handler.sequence.Add(1))
	}

	var err error
	switch input.Kind {
	case "inject_item":
		if input.DurationMS != nil || input.BoolValue != nil || input.Fault != nil {
			err = fmt.Errorf("inject_item has unexpected payload")
		} else if input.Item == nil {
			err = fmt.Errorf("item is required")
		} else {
			action := spec.Action{Kind: "inject_item", Item: input.Item}
			if err = action.Validate(); err == nil {
				err = handler.engine.InjectItem(*input.Item, correlationID)
			}
		}
	case "advance_time":
		if input.DurationMS == nil || input.BoolValue != nil || input.Item != nil || input.Fault != nil {
			err = fmt.Errorf("advance_time requires only durationMs")
		} else if *input.DurationMS < 0 || *input.DurationMS > 60_000 {
			err = fmt.Errorf("durationMs is out of bounds")
		} else {
			err = handler.engine.Advance(*input.DurationMS, correlationID)
		}
	case "inject_fault":
		if input.DurationMS != nil || input.BoolValue != nil || input.Item != nil {
			err = fmt.Errorf("inject_fault has unexpected payload")
		} else if input.Fault == nil || input.Fault.Active == nil {
			err = fmt.Errorf("typed fault is required")
		} else {
			action := spec.Action{Kind: "inject_fault", Fault: input.Fault}
			if err = action.Validate(); err == nil {
				err = handler.engine.InjectFault(*input.Fault, correlationID)
			}
		}
	case "set_emergency_stop":
		if input.DurationMS != nil || input.Item != nil || input.Fault != nil || input.BoolValue == nil {
			err = fmt.Errorf("boolValue is required")
		} else {
			handler.engine.SetEmergencyStop(*input.BoolValue, correlationID)
		}
	case "restart_plant":
		if input.DurationMS != nil || input.BoolValue != nil || input.Item != nil || input.Fault != nil {
			err = fmt.Errorf("restart_plant takes no payload")
		} else {
			handler.engine.Restart(correlationID)
		}
	case "set_connection_state":
		if input.DurationMS != nil || input.Item != nil || input.Fault != nil || input.BoolValue == nil {
			err = fmt.Errorf("boolValue is required")
		} else {
			handler.engine.SetConnection(*input.BoolValue, correlationID)
			if !*input.BoolValue {
				handler.dropConnections()
			}
		}
	default:
		err = fmt.Errorf("unknown control action %q", input.Kind)
	}
	if err != nil {
		writeJSON(response, http.StatusUnprocessableEntity, map[string]any{"error": err.Error()})
		return
	}
	writeJSON(response, http.StatusOK, map[string]any{"status": "accepted", "state": handler.engine.Snapshot()})
}

func writeJSON(response http.ResponseWriter, status int, value any) {
	response.Header().Set("Content-Type", "application/json")
	response.WriteHeader(status)
	_ = json.NewEncoder(response).Encode(value)
}
