package postalplan

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

type goldenVector struct {
	Input         string `json:"input"`
	CanonicalJSON string `json:"canonicalJson"`
	Checksum      string `json:"checksum"`
}

func TestCrossLanguageGoldenVector(t *testing.T) {
	root := filepath.Clean(filepath.Join("..", "..", ".."))
	goldenBytes, err := os.ReadFile(filepath.Join(root, "contracts", "postal", "golden", "sort-plan-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	var golden goldenVector
	if err := json.Unmarshal(goldenBytes, &golden); err != nil {
		t.Fatal(err)
	}
	input, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(golden.Input)))
	if err != nil {
		t.Fatal(err)
	}
	canonical, err := Parse(input)
	if err != nil {
		t.Fatal(err)
	}
	if canonical.JSON != golden.CanonicalJSON || canonical.Checksum != golden.Checksum {
		t.Fatalf("golden mismatch\njson=%s\nchecksum=%s", canonical.JSON, canonical.Checksum)
	}
}
