// Command server is the entrypoint for the internal WhatsApp protocol engine.
// This process is NEVER exposed publicly (see docker-compose.yml: it has no
// published host port). Only the C# API talks to it, over the Docker network.
//
// ENGINE_MODE selects the session manager:
//
//	real      (default) whatsmeow-backed, talks to WhatsApp for real
//	simulated in-memory fake with /simulate-* routes, for deterministic tests
package main

import (
	"io"
	"log"
	"net/http"
	"os"
	"strings"

	"github.com/bimbo/whatsapp-engine/internal/api"
	"github.com/bimbo/whatsapp-engine/internal/engine"
)

func main() {
	// Optional second log destination, so bans, logouts and connect failures
	// survive after the terminal is closed.
	if path := os.Getenv("ENGINE_LOG_FILE"); path != "" {
		file, err := os.OpenFile(path, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o600)
		if err != nil {
			log.Fatalf("open ENGINE_LOG_FILE: %v", err)
		}
		defer file.Close()
		log.SetOutput(io.MultiWriter(os.Stderr, file))
	}

	addr := envOr("ENGINE_LISTEN_ADDR", ":8081")

	var router http.Handler
	switch mode := strings.ToLower(envOr("ENGINE_MODE", "real")); mode {
	case "real":
		sessionDir := envOr("WHATSAPP_SESSION_DIR", "./data/sessions")
		deviceName := envOr("WHATSAPP_DEVICE_NAME", "WhatsApp Gateway")
		manager := engine.NewRealManager(sessionDir, strings.ToUpper(envOr("WHATSMEOW_LOG_LEVEL", "WARN")), deviceName)
		go manager.RestoreSessions()
		router = api.NewRouter(manager)
		log.Printf("whatsapp-engine: real whatsmeow mode, sessions in %s", sessionDir)
	case "simulated":
		router = api.NewRouter(engine.NewManager())
		log.Printf("whatsapp-engine: SIMULATED mode (no real WhatsApp connection; test use only)")
	default:
		log.Fatalf("unknown ENGINE_MODE %q (expected \"real\" or \"simulated\")", mode)
	}

	log.Printf("whatsapp-engine listening on %s (internal only)", addr)
	if err := http.ListenAndServe(addr, router); err != nil {
		log.Fatalf("server failed: %v", err)
	}
}

func envOr(key, fallback string) string {
	if value := strings.TrimSpace(os.Getenv(key)); value != "" {
		return value
	}
	return fallback
}
