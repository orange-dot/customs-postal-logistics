package postalplan

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"slices"
	"strings"
	"time"
)

type Document struct {
	SchemaVersion   int     `json:"schemaVersion"`
	CenterProfileID string  `json:"centerProfileId"`
	TopologyDigest  string  `json:"topologyDigest"`
	PlanID          string  `json:"planId"`
	PlanVersion     string  `json:"planVersion"`
	EffectiveFrom   string  `json:"effectiveFrom"`
	ExpiresAt       string  `json:"expiresAt"`
	Entries         []Entry `json:"entries"`
}

type Entry struct {
	RoutingCode        string `json:"routingCode"`
	LogicalDestination string `json:"logicalDestination"`
	PhysicalPort       uint16 `json:"physicalPort"`
}

type Canonical struct {
	JSON     string
	Checksum string
}

func Parse(data []byte) (Canonical, error) {
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	var document Document
	if err := decoder.Decode(&document); err != nil {
		return Canonical{}, err
	}
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		return Canonical{}, errors.New("sort plan contains trailing JSON")
	}
	if err := normalize(&document); err != nil {
		return Canonical{}, err
	}
	canonical, err := json.Marshal(document)
	if err != nil {
		return Canonical{}, err
	}
	digest := sha256.Sum256(canonical)
	return Canonical{JSON: string(canonical), Checksum: hex.EncodeToString(digest[:])}, nil
}

func normalize(document *Document) error {
	document.CenterProfileID = strings.TrimSpace(document.CenterProfileID)
	document.TopologyDigest = strings.ToLower(strings.TrimSpace(document.TopologyDigest))
	document.PlanID = strings.TrimSpace(document.PlanID)
	document.PlanVersion = strings.TrimSpace(document.PlanVersion)
	if document.SchemaVersion != 1 || document.CenterProfileID == "" || len(document.TopologyDigest) != 64 ||
		document.PlanID == "" || document.PlanVersion == "" || len(document.Entries) == 0 {
		return errors.New("sort plan header is invalid")
	}
	effective, err := time.Parse("2006-01-02T15:04:05.0000000Z", document.EffectiveFrom)
	if err != nil {
		return fmt.Errorf("effectiveFrom is not canonical UTC round-trip time: %w", err)
	}
	expires, err := time.Parse("2006-01-02T15:04:05.0000000Z", document.ExpiresAt)
	if err != nil || !effective.Before(expires) {
		return errors.New("expiresAt is invalid or does not follow effectiveFrom")
	}
	for index := range document.Entries {
		entry := &document.Entries[index]
		entry.RoutingCode = strings.ToUpper(strings.TrimSpace(entry.RoutingCode))
		entry.LogicalDestination = strings.TrimSpace(entry.LogicalDestination)
		if entry.RoutingCode == "" || entry.LogicalDestination == "" || entry.PhysicalPort == 0 {
			return errors.New("sort plan entry is invalid")
		}
	}
	slices.SortFunc(document.Entries, func(left, right Entry) int {
		return strings.Compare(left.RoutingCode, right.RoutingCode)
	})
	for index := 1; index < len(document.Entries); index++ {
		if document.Entries[index-1].RoutingCode == document.Entries[index].RoutingCode {
			return fmt.Errorf("duplicate routing code %q", document.Entries[index].RoutingCode)
		}
	}
	return nil
}
