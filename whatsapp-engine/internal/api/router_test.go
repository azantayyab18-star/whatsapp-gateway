package api

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/bimbo/whatsapp-engine/internal/engine"
)

func newTestRouter() (http.Handler, *engine.Manager) {
	m := engine.NewManager()
	return NewRouter(m), m
}

func doJSON(t *testing.T, router http.Handler, method, path string, body any) *httptest.ResponseRecorder {
	t.Helper()

	var reader *bytes.Reader
	if body != nil {
		b, err := json.Marshal(body)
		if err != nil {
			t.Fatalf("failed to marshal request body: %v", err)
		}
		reader = bytes.NewReader(b)
	} else {
		reader = bytes.NewReader(nil)
	}

	req := httptest.NewRequest(method, path, reader)
	rec := httptest.NewRecorder()
	router.ServeHTTP(rec, req)
	return rec
}

func TestHealthEndpoint(t *testing.T) {
	router, _ := newTestRouter()
	rec := doJSON(t, router, http.MethodGet, "/internal/health", nil)
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d", rec.Code)
	}
}

func TestGetEvents_onEmptyQueue_returnsEmptyJSONArray(t *testing.T) {
	router, _ := newTestRouter()
	rec := doJSON(t, router, http.MethodGet, "/internal/events", nil)
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d", rec.Code)
	}
	if got := rec.Body.String(); got != "[]\n" {
		t.Fatalf("expected an empty JSON array (not null), got %q", got)
	}
}

func TestSimulateIncomingMessage_thenGetEvents_roundTrips(t *testing.T) {
	router, m := newTestRouter()
	m.CreateInstance("inst-1")
	_ = m.Connect("inst-1")
	_ = m.SimulateScan("inst-1", "+10000000000")

	rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/simulate-incoming-message",
		simulateIncomingMessageRequest{FromJid: "222@s.whatsapp.net", Text: "hello via HTTP"})
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d: %s", rec.Code, rec.Body.String())
	}

	eventsRec := doJSON(t, router, http.MethodGet, "/internal/events?take=10", nil)
	if eventsRec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d", eventsRec.Code)
	}

	var events []eventResponse
	if err := json.Unmarshal(eventsRec.Body.Bytes(), &events); err != nil {
		t.Fatalf("failed to unmarshal events response: %v", err)
	}
	if len(events) != 1 {
		t.Fatalf("expected exactly 1 event, got %d", len(events))
	}
	if events[0].Type != "message.received" {
		t.Fatalf("expected type %q, got %q", "message.received", events[0].Type)
	}
	if events[0].InstanceId != "inst-1" {
		t.Fatalf("expected instanceId %q, got %q", "inst-1", events[0].InstanceId)
	}
	if repeated := doJSON(t, router, http.MethodGet, "/internal/events?take=10", nil); repeated.Body.String() != eventsRec.Body.String() {
		t.Fatalf("peek changed the queue: %s", repeated.Body.String())
	}
	ack := doJSON(t, router, http.MethodPost, "/internal/events/ack", map[string]string{"upToId": events[0].Id})
	if ack.Code != http.StatusNoContent {
		t.Fatalf("ack status = %d", ack.Code)
	}
	if next := doJSON(t, router, http.MethodGet, "/internal/events", nil); next.Body.String() != "[]\n" {
		t.Fatalf("expected empty queue, got %s", next.Body.String())
	}

}

func TestSimulateIncomingMessage_onUnknownInstance_returns404(t *testing.T) {
	router, _ := newTestRouter()

	rec := doJSON(t, router, http.MethodPost, "/internal/instances/missing/simulate-incoming-message",
		simulateIncomingMessageRequest{FromJid: "222@s.whatsapp.net", Text: "hi"})
	if rec.Code != http.StatusNotFound {
		t.Fatalf("expected 404, got %d", rec.Code)
	}
}

func TestSimulateIncomingMessage_onDisconnectedInstance_returns409(t *testing.T) {
	router, m := newTestRouter()
	m.CreateInstance("inst-1")

	rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/simulate-incoming-message",
		simulateIncomingMessageRequest{FromJid: "222@s.whatsapp.net", Text: "hi"})
	if rec.Code != http.StatusConflict {
		t.Fatalf("expected 409, got %d", rec.Code)
	}
}

func TestCreateConnectScanSendText_endToEnd(t *testing.T) {
	router, _ := newTestRouter()

	if rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/create", nil); rec.Code != http.StatusCreated {
		t.Fatalf("create: expected 201, got %d", rec.Code)
	}
	if rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/connect", nil); rec.Code != http.StatusOK {
		t.Fatalf("connect: expected 200, got %d", rec.Code)
	}
	if rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/simulate-scan",
		simulateScanRequest{PhoneNumber: "+10000000000"}); rec.Code != http.StatusOK {
		t.Fatalf("simulate-scan: expected 200, got %d", rec.Code)
	}

	rec := doJSON(t, router, http.MethodPost, "/internal/instances/inst-1/send-text",
		sendTextRequest{ToJid: "222@s.whatsapp.net", Text: "hi"})
	if rec.Code != http.StatusOK {
		t.Fatalf("send-text: expected 200, got %d: %s", rec.Code, rec.Body.String())
	}

	var resp sendResponse
	if err := json.Unmarshal(rec.Body.Bytes(), &resp); err != nil {
		t.Fatalf("failed to unmarshal send-text response: %v", err)
	}
	if resp.ExternalMessageId == "" {
		t.Fatal("expected a non-empty externalMessageId")
	}
}

// stubManager satisfies the router manager interface but is NOT a
// simulator, like the real whatsmeow-backed engine.
type stubManager struct {
	qrCode  string
	ready   bool
	sendErr error
}

func (s *stubManager) CreateInstance(string) error { return nil }
func (s *stubManager) Connect(string) error        { return nil }
func (s *stubManager) GetQR(string) (string, time.Time, bool, error) {
	return s.qrCode, time.Now().Add(time.Minute), s.ready, nil
}
func (s *stubManager) GetStatus(string) (string, string, error) {
	return engine.StatusConnected, "", nil
}
func (s *stubManager) SendText(string, string, string) (string, error) {
	return "id", s.sendErr
}
func (s *stubManager) SendMedia(string, string, *string, *string, *string, *string, bool) (string, error) {
	return "id", s.sendErr
}
func (s *stubManager) Logout(string) error           { return nil }
func (s *stubManager) PeekEvents(int) []engine.Event { return nil }
func (s *stubManager) AckEvents(string)              {}

func TestSimulatorRoutesAreAbsentForNonSimulatorManagers(t *testing.T) {
	router := NewRouter(&stubManager{})
	for _, path := range []string{"/internal/instances/x/simulate-scan", "/internal/instances/x/simulate-incoming-message"} {
		if rec := doJSON(t, router, http.MethodPost, path, map[string]string{}); rec.Code != http.StatusNotFound {
			t.Fatalf("%s: got %d, want 404", path, rec.Code)
		}
	}
}

func TestClientErrorsMapTo400(t *testing.T) {
	for _, err := range []error{engine.ErrInvalidJID, engine.ErrInvalidInstance, fmt.Errorf("%w: too big", engine.ErrMediaRejected)} {
		router := NewRouter(&stubManager{sendErr: err})
		rec := doJSON(t, router, http.MethodPost, "/internal/instances/x/send-text", map[string]string{"toJid": "1", "text": "t"})
		if rec.Code != http.StatusBadRequest {
			t.Fatalf("%v: got %d, want 400", err, rec.Code)
		}
	}
	router := NewRouter(&stubManager{sendErr: errors.New("websocket closed")})
	rec := doJSON(t, router, http.MethodPost, "/internal/instances/x/send-text", map[string]string{"toJid": "1", "text": "t"})
	if rec.Code != http.StatusInternalServerError {
		t.Fatalf("unexpected errors must stay 500 (retryable), got %d", rec.Code)
	}
}

func TestQRIncludesPNGOnlyWhenReady(t *testing.T) {
	var resp struct {
		QrCode  string  `json:"qrCode"`
		Ready   bool    `json:"ready"`
		QrImage *string `json:"qrImage"`
	}
	rec := doJSON(t, NewRouter(&stubManager{qrCode: "2@abc", ready: true}), http.MethodGet, "/internal/instances/x/qr", nil)
	_ = json.Unmarshal(rec.Body.Bytes(), &resp)
	if !resp.Ready || resp.QrImage == nil || !strings.HasPrefix(*resp.QrImage, "data:image/png;base64,") {
		t.Fatalf("ready QR response = %s", rec.Body.String())
	}

	resp.QrImage = nil
	rec = doJSON(t, NewRouter(&stubManager{}), http.MethodGet, "/internal/instances/x/qr", nil)
	_ = json.Unmarshal(rec.Body.Bytes(), &resp)
	if resp.Ready || resp.QrImage != nil {
		t.Fatalf("not-ready QR response = %s", rec.Body.String())
	}
}
