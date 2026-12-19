// Package api exposes the internal HTTP surface the C# WhatsAppGateway.Api
// talks to (WhatsMeowEngineClient, in Infrastructure). This process is
// never exposed publicly — see docker-compose.yml, where whatsapp-engine
// has no published host port; the Docker network boundary is the existing
// security model, not anything in this package.
//
// Routes:
//
//	POST /internal/instances/{id}/create        (idempotent)
//	POST /internal/instances/{id}/connect
//	GET  /internal/instances/{id}/qr
//	GET  /internal/instances/{id}/status
//	POST /internal/instances/{id}/send-text
//	POST /internal/instances/{id}/send-media
//	POST /internal/instances/{id}/logout
//	POST /internal/instances/{id}/simulate-scan             (ENGINE_MODE=simulated only)
//	POST /internal/instances/{id}/simulate-incoming-message (ENGINE_MODE=simulated only)
//	GET  /internal/events                                   (Phase 7 — see manager.go's Event/PeekEvents)
//	GET  /internal/health
package api

import (
	"encoding/base64"
	"encoding/json"
	"errors"
	"log"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/bimbo/whatsapp-engine/internal/engine"
	qrcode "github.com/skip2/go-qrcode"
)

type manager interface {
	CreateInstance(string) error
	Connect(string) error
	GetQR(string) (string, time.Time, bool, error)
	GetStatus(string) (string, string, error)
	SendText(string, string, string) (string, error)
	SendMedia(string, string, *string, *string, *string, *string, bool) (string, error)
	Logout(string) error
	PeekEvents(int) []engine.Event
	AckEvents(string)
}

// simulator is implemented only by the simulated engine.Manager. The
// simulate-* routes exist only when the running manager implements it, so a
// real-mode engine never exposes them.
type simulator interface {
	SimulateScan(id, phoneNumber string) error
	SimulateIncomingMessage(id, fromJID, text string) error
}

func NewRouter(manager manager) http.Handler {
	mux := http.NewServeMux()
	h := &handler{manager: manager}

	mux.HandleFunc("/internal/health", handleHealth)
	mux.HandleFunc("POST /internal/instances/{id}/create", h.create)
	mux.HandleFunc("POST /internal/instances/{id}/connect", h.connect)
	mux.HandleFunc("GET /internal/instances/{id}/qr", h.getQR)
	mux.HandleFunc("GET /internal/instances/{id}/status", h.getStatus)
	mux.HandleFunc("POST /internal/instances/{id}/send-text", h.sendText)
	mux.HandleFunc("POST /internal/instances/{id}/send-media", h.sendMedia)
	mux.HandleFunc("POST /internal/instances/{id}/logout", h.logout)
	if _, ok := manager.(simulator); ok {
		mux.HandleFunc("POST /internal/instances/{id}/simulate-scan", h.simulateScan)
		mux.HandleFunc("POST /internal/instances/{id}/simulate-incoming-message", h.simulateIncomingMessage)
	}
	mux.HandleFunc("GET /internal/events", h.getEvents)
	mux.HandleFunc("POST /internal/events/ack", h.ackEvents)

	return mux
}

type handler struct {
	manager manager
}

func handleHealth(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, map[string]string{"status": "healthy"})
}

func (h *handler) create(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if err := h.manager.CreateInstance(id); err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusCreated, map[string]string{"status": "created"})
}

func (h *handler) connect(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if err := h.manager.Connect(id); err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "connecting"})
}

func (h *handler) getQR(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	qrCode, expiresAt, ready, err := h.manager.GetQR(id)
	if err != nil {
		writeEngineError(w, err)
		return
	}
	resp := qrResponse{QrCode: qrCode, ExpiresAt: expiresAt, Ready: ready}
	if ready && qrCode != "" {
		// A ready-to-display PNG, so a human can scan it without a separate
		// QR renderer. Never logged (it is a live pairing credential).
		if png, err := qrcode.Encode(qrCode, qrcode.Medium, 320); err == nil {
			image := "data:image/png;base64," + base64.StdEncoding.EncodeToString(png)
			resp.QrImage = &image
		}
	}
	writeJSON(w, http.StatusOK, resp)
}

func (h *handler) getStatus(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	status, phoneNumber, err := h.manager.GetStatus(id)
	if err != nil {
		writeEngineError(w, err)
		return
	}

	var phone *string
	if phoneNumber != "" {
		phone = &phoneNumber
	}
	writeJSON(w, http.StatusOK, statusResponse{Status: status, PhoneNumber: phone})
}

func (h *handler) sendText(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")

	var req sendTextRequest
	if !decodeJSON(w, r, &req) {
		return
	}

	// NEVER log req.Text (message content) or the target JID beyond what's
	// needed for correlation — matches Phase 6's "no secrets/sensitive
	// content in logs" requirement, applied here to message bodies too.
	externalID, err := h.manager.SendText(id, req.ToJid, req.Text)
	if err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, sendResponse{ExternalMessageId: externalID, Status: "sent"})
}

func (h *handler) sendMedia(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")

	var req sendMediaRequest
	if !decodeJSON(w, r, &req) {
		return
	}

	externalID, err := h.manager.SendMedia(id, req.ToJid, req.MediaUrl, req.Caption, req.FileName, req.MimeType, req.AsDocument)
	if err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, sendResponse{ExternalMessageId: externalID, Status: "sent"})
}

func (h *handler) logout(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if err := h.manager.Logout(id); err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "logged_out"})
}

func (h *handler) simulateScan(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	sim, ok := h.manager.(simulator)
	if !ok {
		writeJSON(w, http.StatusNotFound, errorResponse{Error: "not found"})
		return
	}

	var req simulateScanRequest
	if !decodeJSON(w, r, &req) {
		return
	}

	if err := sim.SimulateScan(id, req.PhoneNumber); err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "connected"})
}

// simulateIncomingMessage exists ONLY for exercising the Phase 7 event
// pipeline in tests — see Manager.SimulateIncomingMessage.
func (h *handler) simulateIncomingMessage(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	sim, ok := h.manager.(simulator)
	if !ok {
		writeJSON(w, http.StatusNotFound, errorResponse{Error: "not found"})
		return
	}

	var req simulateIncomingMessageRequest
	if !decodeJSON(w, r, &req) {
		return
	}

	if err := sim.SimulateIncomingMessage(id, req.FromJid, req.Text); err != nil {
		writeEngineError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "queued"})
}

func (h *handler) getEvents(w http.ResponseWriter, r *http.Request) {
	take := 50
	if raw := r.URL.Query().Get("take"); raw != "" {
		if parsed, err := strconv.Atoi(raw); err == nil && parsed > 0 {
			take = parsed
		}
	}

	events := h.manager.PeekEvents(take)
	resp := make([]eventResponse, 0, len(events))
	for _, e := range events {
		resp = append(resp, eventResponse{
			Id:         e.ID,
			InstanceId: e.InstanceID,
			Type:       e.Type,
			Payload:    e.Payload,
			OccurredAt: e.OccurredAt,
		})
	}
	writeJSON(w, http.StatusOK, resp)
}

func (h *handler) ackEvents(w http.ResponseWriter, r *http.Request) {
	var request struct {
		UpToID string `json:"upToId"`
	}
	if !decodeJSON(w, r, &request) {
		return
	}
	if strings.TrimSpace(request.UpToID) == "" {
		writeJSON(w, http.StatusBadRequest, errorResponse{Error: "upToId is required"})
		return
	}
	h.manager.AckEvents(request.UpToID)
	w.WriteHeader(http.StatusNoContent)
}

func decodeJSON(w http.ResponseWriter, r *http.Request, dst any) bool {
	defer func() { _ = r.Body.Close() }()
	if err := json.NewDecoder(r.Body).Decode(dst); err != nil {
		writeJSON(w, http.StatusBadRequest, errorResponse{Error: "malformed request body"})
		return false
	}
	return true
}

func writeEngineError(w http.ResponseWriter, err error) {
	switch {
	case errors.Is(err, engine.ErrInstanceNotFound):
		writeJSON(w, http.StatusNotFound, errorResponse{Error: "instance not found"})
	case errors.Is(err, engine.ErrNotConnected):
		writeJSON(w, http.StatusConflict, errorResponse{Error: "instance is not connected"})
	case errors.Is(err, engine.ErrInvalidInstance), errors.Is(err, engine.ErrInvalidJID), errors.Is(err, engine.ErrMediaRejected):
		// Permanent: retrying the identical request can not succeed, so the
		// gateway maps 4xx to EngineRequestRejected and does not retry.
		writeJSON(w, http.StatusBadRequest, errorResponse{Error: err.Error()})
	default:
		log.Printf("unexpected engine error: %v", err)
		writeJSON(w, http.StatusInternalServerError, errorResponse{Error: "internal engine error"})
	}
}

func writeJSON(w http.ResponseWriter, status int, body any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(body)
}
