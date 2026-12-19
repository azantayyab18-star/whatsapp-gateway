package engine

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"sync"
	"testing"
	"time"

	"github.com/google/uuid"
	"go.mau.fi/whatsmeow"
	waE2E "go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
	"google.golang.org/protobuf/proto"
)

// fakeSession stands in for a whatsmeow client. Tests drive it the way the
// WhatsApp server would: by emitting events and QR channel items.
type fakeSession struct {
	mu         sync.Mutex
	handlers   []whatsmeow.EventHandler
	jid        types.JID
	connected  bool
	closed     bool
	qrChan     chan whatsmeow.QRChannelItem
	connectErr error
	logoutErr  error
	logouts    int
	sent       []sentMessage
	uploads    []whatsmeow.MediaType
}

type sentMessage struct {
	to      types.JID
	message *waE2E.Message
}

func (f *fakeSession) Connect() error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.connectErr != nil {
		return f.connectErr
	}
	f.connected = true
	return nil
}
func (f *fakeSession) Disconnect()       { f.mu.Lock(); f.connected = false; f.mu.Unlock() }
func (f *fakeSession) IsConnected() bool { f.mu.Lock(); defer f.mu.Unlock(); return f.connected }
func (f *fakeSession) IsLoggedIn() bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.connected && !f.jid.IsEmpty()
}
func (f *fakeSession) OwnJID() types.JID { f.mu.Lock(); defer f.mu.Unlock(); return f.jid }
func (f *fakeSession) Close() error {
	f.mu.Lock()
	f.closed, f.connected = true, false
	f.mu.Unlock()
	return nil
}
func (f *fakeSession) Logout(context.Context) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.logouts++
	return f.logoutErr
}
func (f *fakeSession) GetQRChannel(context.Context) (<-chan whatsmeow.QRChannelItem, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.qrChan = make(chan whatsmeow.QRChannelItem, 8)
	return f.qrChan, nil
}
func (f *fakeSession) SendMessage(_ context.Context, to types.JID, message *waE2E.Message, _ ...whatsmeow.SendRequestExtra) (whatsmeow.SendResponse, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.sent = append(f.sent, sentMessage{to: to, message: message})
	return whatsmeow.SendResponse{ID: "3EB0TESTID"}, nil
}
func (f *fakeSession) Upload(_ context.Context, data []byte, mediaType whatsmeow.MediaType) (whatsmeow.UploadResponse, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.uploads = append(f.uploads, mediaType)
	return whatsmeow.UploadResponse{URL: "https://mmg.example/x", DirectPath: "/x", FileLength: uint64(len(data))}, nil
}
func (f *fakeSession) AddEventHandler(handler whatsmeow.EventHandler) uint32 {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.handlers = append(f.handlers, handler)
	return uint32(len(f.handlers))
}
func (f *fakeSession) emit(evt any) {
	f.mu.Lock()
	handlers := append([]whatsmeow.EventHandler(nil), f.handlers...)
	f.mu.Unlock()
	for _, h := range handlers {
		h(evt)
	}
}
func (f *fakeSession) qr() chan whatsmeow.QRChannelItem {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.qrChan
}

// fakeStore hands out fakeSessions and remembers which were "persisted".
type fakeStore struct {
	mu       sync.Mutex
	sessions map[string]*fakeSession // most recently opened per instance
	paired   map[string]types.JID    // what a fresh Open would load
	deleted  map[string]int
}

func newFakeStore() *fakeStore {
	return &fakeStore{sessions: map[string]*fakeSession{}, paired: map[string]types.JID{}, deleted: map[string]int{}}
}
func (s *fakeStore) Open(id string) (session, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	sess := &fakeSession{jid: s.paired[id]}
	s.sessions[id] = sess
	return sess, nil
}
func (s *fakeStore) Delete(id string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	delete(s.paired, id)
	s.deleted[id]++
	return nil
}
func (s *fakeStore) List() ([]string, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	var ids []string
	for id := range s.paired {
		ids = append(ids, id)
	}
	return ids, nil
}
func (s *fakeStore) session(id string) *fakeSession {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.sessions[id]
}
func (s *fakeStore) deletes(id string) int {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.deleted[id]
}

func newTestRealManager(t *testing.T) (*RealManager, *fakeStore) {
	t.Helper()
	store := newFakeStore()
	return newRealManager(store, newMediaFetcher(func(netip.AddrPort) bool { return true })), store
}

func mustStatus(t *testing.T, m *RealManager, id, want string) {
	t.Helper()
	got, _, err := m.GetStatus(id)
	if err != nil {
		t.Fatalf("GetStatus: %v", err)
	}
	if got != want {
		t.Fatalf("status = %q, want %q", got, want)
	}
}

// eventually polls cond, for state changed by background goroutines.
func eventually(t *testing.T, cond func() bool) {
	t.Helper()
	deadline := time.Now().Add(2 * time.Second)
	for !cond() {
		if time.Now().After(deadline) {
			t.Fatal("condition not reached in time")
		}
		time.Sleep(5 * time.Millisecond)
	}
}

func statusIs(m *RealManager, id, want string) func() bool {
	return func() bool { got, _, _ := m.GetStatus(id); return got == want }
}

var phoneJID = types.NewJID("923001234567", types.DefaultUserServer)

func TestRealManager_RejectsNonUUIDInstanceIDs(t *testing.T) {
	m, _ := newTestRealManager(t)
	if err := m.CreateInstance("../../etc/passwd"); !errors.Is(err, ErrInvalidInstance) {
		t.Fatalf("CreateInstance err = %v, want ErrInvalidInstance", err)
	}
	if _, _, err := m.GetStatus("not-a-uuid"); !errors.Is(err, ErrInvalidInstance) {
		t.Fatalf("GetStatus err = %v, want ErrInvalidInstance", err)
	}
}

func TestRealManager_UnknownInstanceIsNotFound(t *testing.T) {
	m, _ := newTestRealManager(t)
	if _, _, err := m.GetStatus(uuid.NewString()); !errors.Is(err, ErrInstanceNotFound) {
		t.Fatalf("err = %v, want ErrInstanceNotFound", err)
	}
}

func TestRealManager_CreateIsIdempotentAndStartsCreated(t *testing.T) {
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	if err := m.CreateInstance(id); err != nil {
		t.Fatal(err)
	}
	first := store.session(id)
	if err := m.CreateInstance(id); err != nil {
		t.Fatal(err)
	}
	if store.session(id) != first {
		t.Fatal("second CreateInstance opened a new session")
	}
	mustStatus(t, m, id, StatusCreated)
}

func TestRealManager_QRPairingFlow(t *testing.T) {
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	_ = m.CreateInstance(id)
	if err := m.Connect(id); err != nil {
		t.Fatal(err)
	}
	mustStatus(t, m, id, StatusConnecting)
	if _, _, ready, _ := m.GetQR(id); ready {
		t.Fatal("QR ready before any code was issued")
	}

	sess := store.session(id)
	sess.qr() <- whatsmeow.QRChannelItem{Event: whatsmeow.QRChannelEventCode, Code: "2@first", Timeout: time.Minute}
	eventually(t, statusIs(m, id, StatusQrRequired))
	code, expires, ready, _ := m.GetQR(id)
	if !ready || code != "2@first" || time.Until(expires) < 50*time.Second {
		t.Fatalf("GetQR = %q %v %v", code, expires, ready)
	}

	// whatsmeow rotates codes; GetQR must follow.
	sess.qr() <- whatsmeow.QRChannelItem{Event: whatsmeow.QRChannelEventCode, Code: "2@second", Timeout: 20 * time.Second}
	eventually(t, func() bool { c, _, _, _ := m.GetQR(id); return c == "2@second" })

	// Connecting again while the QR flow is live must not restart it.
	if err := m.Connect(id); err != nil {
		t.Fatal(err)
	}
	if c, _, _, _ := m.GetQR(id); c != "2@second" {
		t.Fatal("second Connect reset the QR flow")
	}

	// Phone scans: PairSuccess, then whatsmeow reconnects and emits Connected.
	sess.emit(&events.PairSuccess{ID: types.NewADJID("923001234567", 0, 12)})
	sess.qr() <- whatsmeow.QRChannelSuccess
	close(sess.qr())
	eventually(t, statusIs(m, id, StatusConnecting))
	sess.mu.Lock()
	sess.jid = types.NewADJID("923001234567", 0, 12)
	sess.mu.Unlock()
	sess.emit(&events.Connected{})

	status, phone, _ := m.GetStatus(id)
	if status != StatusConnected || phone != "923001234567" {
		t.Fatalf("after pairing: %q %q", status, phone)
	}
	if _, _, ready, _ := m.GetQR(id); ready {
		t.Fatal("QR still reported ready after pairing")
	}
}

func TestRealManager_QRTimeoutAllowsReconnect(t *testing.T) {
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	_ = m.CreateInstance(id)
	_ = m.Connect(id)
	sess := store.session(id)
	first := sess.qr()
	first <- whatsmeow.QRChannelItem{Event: whatsmeow.QRChannelEventCode, Code: "2@x", Timeout: time.Minute}
	eventually(t, statusIs(m, id, StatusQrRequired))

	sess.Disconnect() // whatsmeow disconnects when it runs out of codes
	first <- whatsmeow.QRChannelTimeout
	close(first)
	eventually(t, statusIs(m, id, StatusDisconnected))
	if _, _, ready, _ := m.GetQR(id); ready {
		t.Fatal("expired QR still ready")
	}

	if err := m.Connect(id); err != nil {
		t.Fatal(err)
	}
	if sess.qr() == first {
		t.Fatal("reconnect did not open a new QR channel")
	}
	mustStatus(t, m, id, StatusConnecting)
}

func TestRealManager_ConnectFailureIsError(t *testing.T) {
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	_ = m.CreateInstance(id)
	store.session(id).connectErr = errors.New("dial tcp: no route")
	if err := m.Connect(id); err == nil {
		t.Fatal("expected error")
	}
	mustStatus(t, m, id, StatusError)
}

func connectedInstance(t *testing.T) (*RealManager, *fakeStore, string) {
	t.Helper()
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	store.paired[id] = phoneJID
	if err := m.CreateInstance(id); err != nil {
		t.Fatal(err)
	}
	mustStatus(t, m, id, StatusDisconnected) // paired but not yet connected
	if err := m.Connect(id); err != nil {
		t.Fatal(err)
	}
	if store.session(id).qr() != nil {
		t.Fatal("paired device must reconnect without a QR flow")
	}
	store.session(id).emit(&events.Connected{})
	mustStatus(t, m, id, StatusConnected)
	return m, store, id
}

func TestRealManager_DisconnectAndAutoReconnectTransitions(t *testing.T) {
	m, store, id := connectedInstance(t)
	sess := store.session(id)
	sess.emit(&events.Disconnected{})
	mustStatus(t, m, id, StatusDisconnected)
	sess.emit(&events.Connected{})
	mustStatus(t, m, id, StatusConnected)
	sess.emit(&events.StreamReplaced{})
	mustStatus(t, m, id, StatusDisconnected)
	sess.emit(&events.ConnectFailure{Reason: events.ConnectFailureServiceUnavailable})
	mustStatus(t, m, id, StatusError)
}

func TestRealManager_SendTextRequiresConnection(t *testing.T) {
	m, _ := newTestRealManager(t)
	id := uuid.NewString()
	_ = m.CreateInstance(id)
	if _, err := m.SendText(id, "923009999999", "hi"); !errors.Is(err, ErrNotConnected) {
		t.Fatalf("err = %v, want ErrNotConnected", err)
	}
}

func TestRealManager_SendTextMapsPhoneNumbersToJIDs(t *testing.T) {
	m, store, id := connectedInstance(t)
	for _, to := range []string{"923009999999", "+923009999999", "923009999999@s.whatsapp.net"} {
		msgID, err := m.SendText(id, to, "hello")
		if err != nil || msgID != "3EB0TESTID" {
			t.Fatalf("SendText(%q) = %q, %v", to, msgID, err)
		}
	}
	for _, sent := range store.session(id).sent {
		if sent.to.String() != "923009999999@s.whatsapp.net" || sent.message.GetConversation() != "hello" {
			t.Fatalf("sent %v %v", sent.to, sent.message)
		}
	}
	if _, err := m.SendText(id, "not a number", "x"); !errors.Is(err, ErrInvalidJID) {
		t.Fatalf("err = %v, want ErrInvalidJID", err)
	}
}

func TestRealManager_SendMediaPicksKindFromMime(t *testing.T) {
	png := []byte("\x89PNG\r\n\x1a\n0000000000000000")
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/photo.png":
			w.Header().Set("Content-Type", "image/png")
			_, _ = w.Write(png)
		case "/report.pdf":
			w.Header().Set("Content-Type", "application/pdf")
			_, _ = w.Write([]byte("%PDF-1.4 test"))
		default:
			http.NotFound(w, r)
		}
	}))
	defer server.Close()

	m, store, id := connectedInstance(t)
	caption := "look"
	if _, err := m.SendMedia(id, "923009999999", proto.String(server.URL+"/photo.png"), &caption, nil, nil, false); err != nil {
		t.Fatal(err)
	}
	if _, err := m.SendMedia(id, "923009999999", proto.String(server.URL+"/report.pdf"), nil, nil, nil, false); err != nil {
		t.Fatal(err)
	}
	if _, err := m.SendMedia(id, "923009999999", proto.String(server.URL+"/photo.png"), nil, proto.String("pic.png"), nil, true); err != nil {
		t.Fatal(err)
	}

	sess := store.session(id)
	img := sess.sent[0].message.GetImageMessage()
	if img == nil || img.GetMimetype() != "image/png" || img.GetCaption() != "look" {
		t.Fatalf("image message = %v", sess.sent[0].message)
	}
	pdf := sess.sent[1].message.GetDocumentMessage()
	if pdf == nil || pdf.GetFileName() != "report.pdf" || pdf.GetMimetype() != "application/pdf" {
		t.Fatalf("non-image media should go as a document: %v", sess.sent[1].message)
	}
	doc := sess.sent[2].message.GetDocumentMessage()
	if doc == nil || doc.GetFileName() != "pic.png" {
		t.Fatalf("asDocument must force a document: %v", sess.sent[2].message)
	}
	if sess.uploads[0] != whatsmeow.MediaImage || sess.uploads[2] != whatsmeow.MediaDocument {
		t.Fatalf("uploads = %v", sess.uploads)
	}

	if _, err := m.SendMedia(id, "923009999999", proto.String(server.URL+"/missing"), nil, nil, nil, false); !errors.Is(err, ErrMediaRejected) {
		t.Fatalf("404 media err = %v, want ErrMediaRejected", err)
	}
	if _, err := m.SendMedia(id, "923009999999", nil, nil, nil, nil, false); !errors.Is(err, ErrMediaRejected) {
		t.Fatalf("missing url err = %v, want ErrMediaRejected", err)
	}
}

func TestRealManager_LogoutWipesSessionAndRepairsFresh(t *testing.T) {
	m, store, id := connectedInstance(t)
	old := store.session(id)

	if err := m.Logout(id); err != nil {
		t.Fatal(err)
	}
	if old.logouts != 1 || !old.closed {
		t.Fatalf("old session: logouts=%d closed=%v", old.logouts, old.closed)
	}
	if store.deletes(id) != 1 {
		t.Fatal("session files were not deleted")
	}
	fresh := store.session(id)
	if fresh == old || !fresh.OwnJID().IsEmpty() {
		t.Fatal("logout must attach a brand-new, unpaired session")
	}
	status, phone, _ := m.GetStatus(id)
	if status != StatusLoggedOut || phone != "" {
		t.Fatalf("after logout: %q %q", status, phone)
	}

	// Late events from the discarded client must not touch the new state.
	old.emit(&events.Connected{})
	mustStatus(t, m, id, StatusLoggedOut)

	// Re-pairing goes through a QR flow on the fresh session.
	if err := m.Connect(id); err != nil {
		t.Fatal(err)
	}
	if fresh.qr() == nil {
		t.Fatal("re-pair did not start a QR flow")
	}
}

func TestRealManager_LogoutStillWipesWhenRemoteLogoutFails(t *testing.T) {
	m, store, id := connectedInstance(t)
	store.session(id).logoutErr = errors.New("timeout")
	if err := m.Logout(id); err != nil {
		t.Fatal(err)
	}
	mustStatus(t, m, id, StatusLoggedOut)
	if store.deletes(id) != 1 {
		t.Fatal("local session not wiped")
	}
}

func TestRealManager_RemoteLogoutResetsSession(t *testing.T) {
	m, store, id := connectedInstance(t)
	old := store.session(id)
	old.emit(&events.LoggedOut{Reason: events.ConnectFailureLoggedOut})
	eventually(t, statusIs(m, id, StatusLoggedOut))
	if store.session(id) == old || store.deletes(id) != 1 {
		t.Fatal("remote logout did not reset the session")
	}
}

func TestRealManager_RestoreSessionsReconnectsPairedOnly(t *testing.T) {
	m, store := newTestRealManager(t)
	paired, unpaired := uuid.NewString(), uuid.NewString()
	store.paired[paired] = phoneJID
	store.paired[unpaired] = types.EmptyJID

	m.RestoreSessions()

	if !store.session(paired).IsConnected() {
		t.Fatal("paired session was not reconnected")
	}
	mustStatus(t, m, paired, StatusConnecting)
	if store.session(unpaired).IsConnected() {
		t.Fatal("unpaired session must not start a QR flow on its own")
	}
	mustStatus(t, m, unpaired, StatusCreated)
}

func TestRealManager_LazyLoadsPersistedInstance(t *testing.T) {
	m, store := newTestRealManager(t)
	id := uuid.NewString()
	store.paired[id] = phoneJID
	status, phone, err := m.GetStatus(id)
	if err != nil || status != StatusDisconnected || phone != "923001234567" {
		t.Fatalf("GetStatus = %q %q %v", status, phone, err)
	}
}

func TestRealManager_InstancesAreIsolated(t *testing.T) {
	m, store, a := connectedInstance(t)
	b := uuid.NewString()
	_ = m.CreateInstance(b)
	mustStatus(t, m, b, StatusCreated)
	store.session(a).emit(&events.Disconnected{})
	mustStatus(t, m, b, StatusCreated)
	if _, err := m.SendText(b, "923009999999", "x"); !errors.Is(err, ErrNotConnected) {
		t.Fatalf("instance b must not be able to send through a: %v", err)
	}
}

func TestRealManager_InboundMessagesBecomeEvents(t *testing.T) {
	m, store, id := connectedInstance(t)
	sess := store.session(id)
	ts := time.Date(2026, 10, 1, 12, 0, 0, 0, time.UTC)
	lidSender := types.NewJID("123456789", types.HiddenUserServer)
	pnSender := types.NewADJID("923007777777", 0, 3)

	sess.emit(&events.Message{
		Info: types.MessageInfo{
			MessageSource: types.MessageSource{Chat: lidSender, Sender: lidSender, SenderAlt: pnSender},
			ID:            "MSG1", Timestamp: ts, PushName: "Ali",
		},
		Message: &waE2E.Message{Conversation: proto.String("salam")},
	})
	// Ignored: our own message, a status update, a reaction.
	sess.emit(&events.Message{Info: types.MessageInfo{MessageSource: types.MessageSource{Chat: pnSender, Sender: phoneJID, IsFromMe: true}, ID: "MINE"},
		Message: &waE2E.Message{Conversation: proto.String("x")}})
	sess.emit(&events.Message{Info: types.MessageInfo{MessageSource: types.MessageSource{Chat: types.StatusBroadcastJID, Sender: pnSender}, ID: "STATUS"},
		Message: &waE2E.Message{Conversation: proto.String("x")}})
	sess.emit(&events.Message{Info: types.MessageInfo{MessageSource: types.MessageSource{Chat: pnSender, Sender: pnSender}, ID: "REACT"},
		Message: &waE2E.Message{ReactionMessage: &waE2E.ReactionMessage{Text: proto.String("+1")}}})
	// Group image: the reply target is the group.
	group := types.NewJID("120363000000000000", types.GroupServer)
	sess.emit(&events.Message{
		Info: types.MessageInfo{
			MessageSource: types.MessageSource{Chat: group, Sender: pnSender, IsGroup: true},
			ID:            "MSG2", Timestamp: ts,
		},
		Message: &waE2E.Message{ImageMessage: &waE2E.ImageMessage{Caption: proto.String("pic")}},
	})

	evts := m.PeekEvents(10)
	if len(evts) != 2 {
		t.Fatalf("got %d events, want 2", len(evts))
	}
	var dm, grp inboundMessage
	_ = json.Unmarshal(evts[0].Payload, &dm)
	_ = json.Unmarshal(evts[1].Payload, &grp)
	if evts[0].Type != "message.received" || evts[0].InstanceID != id || !evts[0].OccurredAt.Equal(ts) {
		t.Fatalf("envelope = %+v", evts[0])
	}
	if dm.MessageID != "MSG1" || dm.FromJID != "923007777777@s.whatsapp.net" || dm.Text != "salam" || dm.Type != "Text" {
		t.Fatalf("dm payload = %+v", dm)
	}
	if grp.FromJID != group.String() || grp.SenderJID != "923007777777@s.whatsapp.net" || grp.Type != "Image" || grp.Text != "pic" {
		t.Fatalf("group payload = %+v", grp)
	}
	m.AckEvents(evts[1].ID)
	if len(m.PeekEvents(10)) != 0 {
		t.Fatal("acknowledged events must be removed")
	}
}

func TestRealManager_EventQueueIsBounded(t *testing.T) {
	m, store, id := connectedInstance(t)
	m.maxEvents = 3
	for i := 0; i < 5; i++ {
		store.session(id).emit(&events.Message{
			Info:    types.MessageInfo{MessageSource: types.MessageSource{Chat: phoneJID, Sender: phoneJID}, ID: fmt.Sprintf("M%d", i)},
			Message: &waE2E.Message{Conversation: proto.String("x")},
		})
	}
	if got := len(m.PeekEvents(10)); got != 3 {
		t.Fatalf("queue length = %d, want 3", got)
	}
}
