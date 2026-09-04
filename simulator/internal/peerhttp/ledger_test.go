package peerhttp

import "testing"

func TestLedgerEvictsLeastRecentlyUsedEntryAtCapacity(t *testing.T) {
	ledger := Ledger[string]{capacity: 2}
	remember := func(requestID string, value string) (string, bool, error) {
		return ledger.Remember(requestID, map[string]string{"value": value}, func(string) string {
			return value
		})
	}

	if _, replay, err := remember("one", "first"); err != nil || replay {
		t.Fatalf("first request: replay=%v err=%v", replay, err)
	}
	if _, replay, err := remember("two", "second"); err != nil || replay {
		t.Fatalf("second request: replay=%v err=%v", replay, err)
	}
	if _, replay, err := remember("one", "first"); err != nil || !replay {
		t.Fatalf("touch first request: replay=%v err=%v", replay, err)
	}
	if _, replay, err := remember("three", "third"); err != nil || replay {
		t.Fatalf("third request: replay=%v err=%v", replay, err)
	}
	if got := ledger.Len(); got != 2 {
		t.Fatalf("ledger length=%d, want 2", got)
	}
	if _, replay, err := remember("two", "second"); err != nil || replay {
		t.Fatalf("evicted request should be new: replay=%v err=%v", replay, err)
	}
}

func TestLedgerRejectsConflictingReplay(t *testing.T) {
	ledger := Ledger[string]{capacity: 2}
	if _, _, err := ledger.Remember("one", "first", func(string) string { return "result" }); err != nil {
		t.Fatal(err)
	}
	if _, _, err := ledger.Remember("one", "different", func(string) string { return "other" }); err != ErrRequestConflict {
		t.Fatalf("conflicting replay error=%v, want %v", err, ErrRequestConflict)
	}
}
