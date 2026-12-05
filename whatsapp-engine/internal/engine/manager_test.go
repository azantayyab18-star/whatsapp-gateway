package engine

import (
	"encoding/json"
	"errors"
	"testing"
)

func TestCreateInstance_isIdempotent(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	m.CreateInstance("a") // must not panic/reset state

	status, _, err := m.GetStatus("a")
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if status != StatusCreated {
		t.Fatalf("expected %q, got %q", StatusCreated, status)
	}
}

func TestConnect_unknownInstance_returnsErrInstanceNotFound(t *testing.T) {
	m := NewManager()
	if err := m.Connect("missing"); !errors.Is(err, ErrInstanceNotFound) {
		t.Fatalf("expected ErrInstanceNotFound, got %v", err)
	}
}

func TestConnectThenScan_transitionsToConnected(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")

	if err := m.Connect("a"); err != nil {
		t.Fatalf("Connect failed: %v", err)
	}
	status, _, _ := m.GetStatus("a")
	if status != StatusQrRequired {
		t.Fatalf("expected %q after Connect, got %q", StatusQrRequired, status)
	}

	if err := m.SimulateScan("a", "+10000000000"); err != nil {
		t.Fatalf("SimulateScan failed: %v", err)
	}
	status, phone, _ := m.GetStatus("a")
	if status != StatusConnected {
		t.Fatalf("expected %q after scan, got %q", StatusConnected, status)
	}
	if phone != "+10000000000" {
		t.Fatalf("expected phone number to be recorded, got %q", phone)
	}
}

func TestSendText_beforeConnected_returnsErrNotConnected(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")

	if _, err := m.SendText("a", "111@s.whatsapp.net", "hello"); !errors.Is(err, ErrNotConnected) {
		t.Fatalf("expected ErrNotConnected, got %v", err)
	}
}

func TestSendText_afterConnected_succeeds(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	_ = m.Connect("a")
	_ = m.SimulateScan("a", "+10000000000")

	id, err := m.SendText("a", "111@s.whatsapp.net", "hello")
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if id == "" {
		t.Fatal("expected a non-empty external message id")
	}
}

func TestLogout_clearsSessionState(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	_ = m.Connect("a")
	_ = m.SimulateScan("a", "+10000000000")

	if err := m.Logout("a"); err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	status, phone, _ := m.GetStatus("a")
	if status != StatusLoggedOut {
		t.Fatalf("expected %q, got %q", StatusLoggedOut, status)
	}
	if phone != "" {
		t.Fatalf("expected phone number cleared, got %q", phone)
	}
}

// --- Phase 7: event queue ---

func TestDequeueEvents_onEmptyQueue_returnsEmptyNotNil(t *testing.T) {
	m := NewManager()
	events := m.DequeueEvents(10)
	if events == nil {
		t.Fatal("expected an empty slice, got nil (this becomes JSON `null`, not `[]`, over the wire)")
	}
	if len(events) != 0 {
		t.Fatalf("expected 0 events, got %d", len(events))
	}
}

func TestSimulateIncomingMessage_requiresConnectedInstance(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")

	if err := m.SimulateIncomingMessage("a", "222@s.whatsapp.net", "hi"); !errors.Is(err, ErrNotConnected) {
		t.Fatalf("expected ErrNotConnected, got %v", err)
	}
}

func TestSimulateIncomingMessage_unknownInstance_returnsErrInstanceNotFound(t *testing.T) {
	m := NewManager()
	if err := m.SimulateIncomingMessage("missing", "222@s.whatsapp.net", "hi"); !errors.Is(err, ErrInstanceNotFound) {
		t.Fatalf("expected ErrInstanceNotFound, got %v", err)
	}
}

func TestSimulateIncomingMessage_enqueuesAMessageReceivedEvent(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	_ = m.Connect("a")
	_ = m.SimulateScan("a", "+10000000000")

	if err := m.SimulateIncomingMessage("a", "222@s.whatsapp.net", "hello there"); err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	events := m.DequeueEvents(10)
	if len(events) != 1 {
		t.Fatalf("expected exactly 1 event, got %d", len(events))
	}

	evt := events[0]
	if evt.InstanceID != "a" {
		t.Fatalf("expected InstanceID %q, got %q", "a", evt.InstanceID)
	}
	if evt.Type != "message.received" {
		t.Fatalf("expected type %q, got %q", "message.received", evt.Type)
	}

	var payload struct {
		MessageId string `json:"messageId"`
		FromJid   string `json:"fromJid"`
		Text      string `json:"text"`
		Type      string `json:"type"`
	}
	if err := json.Unmarshal(evt.Payload, &payload); err != nil {
		t.Fatalf("payload did not deserialize: %v", err)
	}
	if payload.FromJid != "222@s.whatsapp.net" {
		t.Fatalf("expected fromJid %q, got %q", "222@s.whatsapp.net", payload.FromJid)
	}
	if payload.Text != "hello there" {
		t.Fatalf("expected text %q, got %q", "hello there", payload.Text)
	}
	if payload.MessageId == "" {
		t.Fatal("expected a non-empty messageId")
	}
}

func TestDequeueEvents_isFIFOAndRemovesWhatItReturns(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	_ = m.Connect("a")
	_ = m.SimulateScan("a", "+10000000000")

	_ = m.SimulateIncomingMessage("a", "111@s.whatsapp.net", "first")
	_ = m.SimulateIncomingMessage("a", "111@s.whatsapp.net", "second")
	_ = m.SimulateIncomingMessage("a", "111@s.whatsapp.net", "third")

	first := m.DequeueEvents(2)
	if len(first) != 2 {
		t.Fatalf("expected 2 events, got %d", len(first))
	}

	var p1, p2 struct {
		Text string `json:"text"`
	}
	_ = json.Unmarshal(first[0].Payload, &p1)
	_ = json.Unmarshal(first[1].Payload, &p2)
	if p1.Text != "first" || p2.Text != "second" {
		t.Fatalf("expected FIFO order [first, second], got [%s, %s]", p1.Text, p2.Text)
	}

	// The first two must be gone — DequeueEvents both returns AND removes.
	remaining := m.DequeueEvents(10)
	if len(remaining) != 1 {
		t.Fatalf("expected 1 remaining event, got %d", len(remaining))
	}
	var p3 struct {
		Text string `json:"text"`
	}
	_ = json.Unmarshal(remaining[0].Payload, &p3)
	if p3.Text != "third" {
		t.Fatalf("expected remaining event to be %q, got %q", "third", p3.Text)
	}

	// And a further dequeue must come back empty, not error/panic.
	empty := m.DequeueEvents(10)
	if len(empty) != 0 {
		t.Fatalf("expected empty, got %d events", len(empty))
	}
}

func TestDequeueEvents_takeLargerThanQueue_returnsWhateverIsAvailable(t *testing.T) {
	m := NewManager()
	m.CreateInstance("a")
	_ = m.Connect("a")
	_ = m.SimulateScan("a", "+10000000000")
	_ = m.SimulateIncomingMessage("a", "111@s.whatsapp.net", "only one")

	events := m.DequeueEvents(999)
	if len(events) != 1 {
		t.Fatalf("expected 1 event, got %d", len(events))
	}
}
