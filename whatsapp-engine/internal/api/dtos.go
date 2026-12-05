package api

import (
	"encoding/json"
	"time"
)

// These mirror WhatsAppGateway.Application.DTOs.EngineDtos on the .NET
// side — the JSON wire format is the actual contract between the two
// processes; there's no shared type, just matching field names/casing.

type errorResponse struct {
	Error string `json:"error"`
}

type qrResponse struct {
	QrCode    string    `json:"qrCode"`
	ExpiresAt time.Time `json:"expiresAt"`
	Ready     bool      `json:"ready"`
	// QrImage is a data:image/png;base64 rendering of QrCode, present only
	// when Ready. Additive: older clients simply ignore it.
	QrImage *string `json:"qrImage,omitempty"`
}

type statusResponse struct {
	Status      string  `json:"status"`
	PhoneNumber *string `json:"phoneNumber"`
}

type sendTextRequest struct {
	ToJid string `json:"toJid"`
	Text  string `json:"text"`
}

type sendMediaRequest struct {
	ToJid      string  `json:"toJid"`
	MediaUrl   *string `json:"mediaUrl"`
	Caption    *string `json:"caption"`
	FileName   *string `json:"fileName"`
	MimeType   *string `json:"mimeType"`
	AsDocument bool    `json:"asDocument"`
}

type sendResponse struct {
	ExternalMessageId string `json:"externalMessageId"`
	Status            string `json:"status"`
}

// simulateScanRequest is only used by the /simulate-scan testing endpoint —
// see manager.go's SimulateScan doc comment for why it exists.
type simulateScanRequest struct {
	PhoneNumber string `json:"phoneNumber"`
}

// simulateIncomingMessageRequest is only used by the
// /simulate-incoming-message testing endpoint — see manager.go's
// SimulateIncomingMessage doc comment for why it exists.
type simulateIncomingMessageRequest struct {
	FromJid string `json:"fromJid"`
	Text    string `json:"text"`
}

// eventResponse mirrors WhatsAppGateway.Application.DTOs.EngineDtos'
// EngineEvent record (via Infrastructure/Engine/EngineWireDtos.cs'
// EngineEventBody) — one entry of the array GET /internal/events returns.
type eventResponse struct {
	Id         string          `json:"id"`
	InstanceId string          `json:"instanceId"`
	Type       string          `json:"type"`
	Payload    json.RawMessage `json:"payload"`
	OccurredAt time.Time       `json:"occurredAt"`
}
