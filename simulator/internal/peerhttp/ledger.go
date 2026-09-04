package peerhttp

import (
	"container/list"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"sync"
)

var ErrRequestConflict = errors.New("request identity reused with different canonical content")

const DefaultLedgerCapacity = 4096

type ledgerEntry[T any] struct {
	hash    string
	value   T
	element *list.Element
}

type Ledger[T any] struct {
	mu       sync.Mutex
	entries  map[string]*ledgerEntry[T]
	order    list.List
	capacity int
}

func (ledger *Ledger[T]) Remember(requestID string, request any, create func(string) T) (T, bool, error) {
	ledger.mu.Lock()
	defer ledger.mu.Unlock()
	var zero T
	if requestID == "" {
		return zero, false, errors.New("requestId is required")
	}
	payload, err := json.Marshal(request)
	if err != nil {
		return zero, false, err
	}
	digest := sha256.Sum256(payload)
	hash := hex.EncodeToString(digest[:])
	if ledger.entries == nil {
		ledger.entries = make(map[string]*ledgerEntry[T])
	}
	if ledger.capacity <= 0 {
		ledger.capacity = DefaultLedgerCapacity
	}
	if existing, ok := ledger.entries[requestID]; ok {
		if existing.hash != hash {
			return zero, false, ErrRequestConflict
		}
		ledger.order.MoveToBack(existing.element)
		return existing.value, true, nil
	}
	if len(ledger.entries) >= ledger.capacity {
		oldest := ledger.order.Front()
		if oldest != nil {
			delete(ledger.entries, oldest.Value.(string))
			ledger.order.Remove(oldest)
		}
	}
	value := create(hash)
	element := ledger.order.PushBack(requestID)
	ledger.entries[requestID] = &ledgerEntry[T]{hash: hash, value: value, element: element}
	return value, false, nil
}

func (ledger *Ledger[T]) Len() int {
	ledger.mu.Lock()
	defer ledger.mu.Unlock()
	return len(ledger.entries)
}

func DecodeJSON(response http.ResponseWriter, request *http.Request, destination any) error {
	request.Body = http.MaxBytesReader(response, request.Body, 64*1024)
	decoder := json.NewDecoder(request.Body)
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(destination); err != nil {
		return err
	}
	if err := decoder.Decode(&struct{}{}); !errors.Is(err, io.EOF) {
		if err == nil {
			return errors.New("request must contain one JSON value")
		}
		return err
	}
	return nil
}

func WriteJSON(response http.ResponseWriter, status int, value any) {
	response.Header().Set("Content-Type", "application/json")
	response.WriteHeader(status)
	_ = json.NewEncoder(response).Encode(value)
}

func DropResponse(response http.ResponseWriter) bool {
	hijacker, ok := response.(http.Hijacker)
	if !ok {
		return false
	}
	connection, _, err := hijacker.Hijack()
	if err != nil {
		return false
	}
	_ = connection.Close()
	return true
}
