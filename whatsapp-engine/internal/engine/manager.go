// Package engine holds per-instance WhatsApp session state.
//
// IMPORTANT — READ BEFORE ASSUMING THIS TALKS TO REAL WHATSAPP:
// This is an in-memory SIMULATED session manager, not a whatsmeow-backed
// one. It does not connect to WhatsApp's servers, does not generate a real
// scannable QR code, and does not send real messages. It exists so the
// full gateway pipeline (API -> Application service -> IWhatsAppEngine ->
// this engine -> back) can be built, wired, and tested end-to-end without
// requiring a real WhatsApp account or phone — which Phase 6 explicitly
// asks for ("Do NOT require a real production WhatsApp number to run the
// automated test suite").
//
// The real, whatsmeow-backed implementation is RealManager
// (real_manager.go); cmd/server/main.go chooses between the two with
// ENGINE_MODE. This simulated Manager is what ENGINE_MODE=simulated serves,
// e.g. for EngineIntegrationTests.
package engine

import (
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"slices"

	"github.com/google/uuid"
	"sync"
	"time"
)

// Status mirrors WhatsAppGateway.Domain.Enums.InstanceStatus on the .NET
// side — kept as plain strings (not a shared type) since the two sides
// only ever exchange JSON, never share Go/C# types directly.
const (
	StatusCreated      = "Created"
	StatusConnecting   = "Connecting"
	StatusQrRequired   = "QrRequired"
	StatusConnected    = "Connected"
	StatusDisconnected = "Disconnected"
	StatusLoggedOut    = "LoggedOut"
	StatusError        = "Error"
)

var (
	ErrInstanceNotFound = errors.New("instance not found")
	ErrNotConnected     = errors.New("instance is not connected")
)

type instanceState struct {
	Status      string
	QRCode      string
	QRExpiresAt time.Time
	PhoneNumber string
}

// Event is one thing the engine has produced for the .NET gateway to react
// to. Phase 7 — see docs/README.md in this package for why this exists
// and what it does (and does not) simulate. Payload is left as raw JSON:
// different event Types have different payload shapes, and this package
// has no need to parse them back out — .NET's EngineEventProcessor is
// what interprets Payload, keyed on Type.
type Event struct {
	ID         string          `json:"id"`
	InstanceID string          `json:"instanceId"`
	Type       string          `json:"type"`
	Payload    json.RawMessage `json:"payload"`
	OccurredAt time.Time       `json:"occurredAt"`
}

// Manager is safe for concurrent use — every operation takes the same
// mutex. That's fine at this engine's current scale (one process, no real
// WhatsApp I/O happening in the background) and mirrors the fact that a
// real whatsmeow-backed Manager would need equivalent per-instance
// synchronization anyway.
type Manager struct {
	mu        sync.Mutex
	instances map[string]*instanceState

	events  []Event
	dropped uint64
}

func NewManager() *Manager {
	return &Manager{instances: make(map[string]*instanceState)}
}

// pushEvent appends one event to the queue. Takes the lock itself — never
// call this while already holding m.mu (see SimulateIncomingMessage for
// the pattern: release the lock, then push).
func (m *Manager) pushEvent(instanceID, eventType string, payload any) {
	body, err := json.Marshal(payload)
	if err != nil {
		// A programmer error (an unmarshalable payload literal), not a
		// runtime/caller error — there's no sensible partial-failure
		// behavior for an event that can't even be serialized, and no
		// caller currently checks a return value here (pushEvent is
		// fire-and-forget by design, matching a real engine's event bus
		// having no synchronous ack from an emit call).
		return
	}

	m.mu.Lock()
	defer m.mu.Unlock()
	m.events = enqueueEvent(m.events, defaultMaxQueuedEvents, &m.dropped, Event{
		ID:         uuid.NewString(),
		InstanceID: instanceID,
		Type:       eventType,
		Payload:    body,
		OccurredAt: time.Now().UTC(),
	})
}

// PeekEvents returns a copy of the oldest events without removing them.
func (m *Manager) PeekEvents(take int) []Event {
	m.mu.Lock()
	defer m.mu.Unlock()
	return peekEvents(m.events, take)
}

func (m *Manager) AckEvents(upToID string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.events = ackEvents(m.events, upToID)
}

func peekEvents(events []Event, take int) []Event {
	return append([]Event{}, events[:min(max(0, take), len(events))]...)
}

func ackEvents(events []Event, upToID string) []Event {
	index := slices.IndexFunc(events, func(e Event) bool { return e.ID == upToID })
	if index < 0 {
		return events
	}
	clear(events[:index+1])
	return events[index+1:]
}

func enqueueEvent(events []Event, limit int, dropped *uint64, event Event) []Event {
	if len(events) >= limit {
		*dropped += 1
		log.Printf("event queue full (%d); dropped oldest event (total dropped: %d)", limit, *dropped)
		events = slices.Delete(events, 0, 1)
	}
	return append(events, event)
}

// CreateInstance is idempotent: creating an already-known instance is not
// an error, since WhatsAppEngineProvider's real flow is expected to call
// this defensively before every Connect.
func (m *Manager) CreateInstance(id string) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	if _, exists := m.instances[id]; exists {
		return nil
	}
	m.instances[id] = &instanceState{Status: StatusCreated}
	return nil
}

// Connect starts pairing. In a real whatsmeow engine this would be
// asynchronous (dial, wait for the server to hand back a QR event); here
// it's synchronous and immediately produces a placeholder QR payload —
// simulated, not a real WhatsApp pairing code, so nothing scannable comes
// out of this.
func (m *Manager) Connect(id string) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return ErrInstanceNotFound
	}

	state.Status = StatusQrRequired
	state.QRCode = fmt.Sprintf("SIMULATED-QR:%s:%d", id, time.Now().UnixNano())
	state.QRExpiresAt = time.Now().Add(2 * time.Minute)
	return nil
}

func (m *Manager) GetQR(id string) (qrCode string, expiresAt time.Time, ready bool, err error) {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return "", time.Time{}, false, ErrInstanceNotFound
	}

	return state.QRCode, state.QRExpiresAt, state.Status == StatusQrRequired, nil
}

// SimulateScan exists ONLY because this engine is simulated — there is no
// real phone to scan the real QR code. In a real whatsmeow engine this
// method would not exist; the transition to Connected would happen when
// the WhatsApp server confirms pairing, pushed as an async event instead.
func (m *Manager) SimulateScan(id string, phoneNumber string) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return ErrInstanceNotFound
	}

	state.Status = StatusConnected
	state.PhoneNumber = phoneNumber
	state.QRCode = ""
	return nil
}

// SimulateIncomingMessage exists ONLY because this engine is simulated —
// there is no real WhatsApp network delivering an inbound message to
// react to. It exists purely to exercise the Phase 7 event pipeline
// (.NET's EngineEventProcessor / GetPendingEventsAsync) end-to-end in
// tests. In a real whatsmeow engine this method would not exist; a
// "message.received" event would instead be pushed here when whatsmeow's
// own event handler observes a real inbound message.
func (m *Manager) SimulateIncomingMessage(id, fromJID, text string) error {
	m.mu.Lock()
	state, ok := m.instances[id]
	if !ok {
		m.mu.Unlock()
		return ErrInstanceNotFound
	}
	if state.Status != StatusConnected {
		m.mu.Unlock()
		return ErrNotConnected
	}
	m.mu.Unlock()

	m.pushEvent(id, "message.received", map[string]string{
		"messageId": fmt.Sprintf("SIMULATED-IN-MSG:%d", time.Now().UnixNano()),
		"fromJid":   fromJID,
		"text":      text,
		"type":      "Text",
	})
	return nil
}

func (m *Manager) GetStatus(id string) (status string, phoneNumber string, err error) {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return "", "", ErrInstanceNotFound
	}

	return state.Status, state.PhoneNumber, nil
}

// SendText only succeeds when Connected — matching Phase 6's Step 5
// instruction not to report success the engine hasn't actually confirmed.
// The returned message ID is a simulated placeholder, not a real WhatsApp
// message ID.
func (m *Manager) SendText(id, toJID, text string) (externalMessageID string, err error) {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return "", ErrInstanceNotFound
	}
	if state.Status != StatusConnected {
		return "", ErrNotConnected
	}

	return fmt.Sprintf("SIMULATED-MSG:%d", time.Now().UnixNano()), nil
}

// SendMedia mirrors SendText's connected-state check; the media itself is
// never actually fetched or sent anywhere by this simulated engine.
func (m *Manager) SendMedia(id, toJID string, mediaURL, caption, fileName, mimeType *string, asDocument bool) (externalMessageID string, err error) {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return "", ErrInstanceNotFound
	}
	if state.Status != StatusConnected {
		return "", ErrNotConnected
	}

	return fmt.Sprintf("SIMULATED-MSG:%d", time.Now().UnixNano()), nil
}

func (m *Manager) Logout(id string) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	state, ok := m.instances[id]
	if !ok {
		return ErrInstanceNotFound
	}

	state.Status = StatusLoggedOut
	state.PhoneNumber = ""
	state.QRCode = ""
	return nil
}
