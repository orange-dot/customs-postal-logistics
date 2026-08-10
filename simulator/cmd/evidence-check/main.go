package main

import (
	"flag"
	"fmt"
	"os"

	"customs-postal-logistics/simulator/internal/evidence"
)

func main() {
	flag.Parse()
	if flag.NArg() == 0 {
		fmt.Fprintln(os.Stderr, "usage: evidence-check BUNDLE [BUNDLE...]")
		os.Exit(2)
	}
	failed := false
	for _, directory := range flag.Args() {
		if err := evidence.Validate(directory); err != nil {
			fmt.Fprintf(os.Stderr, "%s: %v\n", directory, err)
			failed = true
			continue
		}
		fmt.Printf("valid evidence bundle: %s\n", directory)
	}
	if failed {
		os.Exit(1)
	}
}
