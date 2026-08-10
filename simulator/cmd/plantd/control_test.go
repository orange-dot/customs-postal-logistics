package main

import (
	"bytes"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"testing"

	"customs-postal-logistics/simulator/internal/plant"
	"customs-postal-logistics/simulator/internal/spec"
)

func TestControlRejectsUnknownActionsAndFields(t *testing.T) {
	handler := newControlHandler(plant.New(testProfile(t), nil), func() {})
	handler.ready.Store(true)
	for _, body := range []string{
		`{"kind":"mutate_storage"}`,
		`{"kind":"advance_time","durationMs":10,"script":"x"}`,
		`{"kind":"restart_plant","durationMs":10}`,
		`{"kind":"inject_item","boolValue":true,"item":{"id":"one","lengthMm":100,"velocityMmPerSecond":100,"expectedExit":"normal"}}`,
	} {
		request := httptest.NewRequest(http.MethodPost, "/v1/actions", bytes.NewBufferString(body))
		response := httptest.NewRecorder()
		handler.ServeHTTP(response, request)
		if response.Code < 400 {
			t.Fatalf("body %s returned %d", body, response.Code)
		}
	}
}

func TestReadinessIsTruthful(t *testing.T) {
	handler := newControlHandler(plant.New(testProfile(t), nil), func() {})
	request := httptest.NewRequest(http.MethodGet, "/health/ready", nil)
	response := httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	if response.Code != http.StatusServiceUnavailable {
		t.Fatalf("starting readiness = %d", response.Code)
	}
	handler.ready.Store(true)
	response = httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	if response.Code != http.StatusOK {
		t.Fatalf("ready status = %d", response.Code)
	}
}

func testProfile(t *testing.T) spec.Profile {
	t.Helper()
	path, err := filepath.Abs(filepath.Join("..", "..", "..", "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	profile, err := spec.LoadProfile(path)
	if err != nil {
		t.Fatal(err)
	}
	return profile
}
