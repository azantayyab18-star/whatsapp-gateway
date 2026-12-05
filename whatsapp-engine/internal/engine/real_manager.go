package engine

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"strings"
	"sync"
	"time"

	"github.com/google/uuid"
	"go.mau.fi/whatsmeow"
	waE2E "go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
	"google.golang.org/protobuf/proto"
)

const (
	defaultMaxQueuedEvents = 10000
	sendTimeout            = 60 * time.Second
	uploadTimeout          = 3 * time.Minute
	logoutTimeout          = 15 * time.Second
)

var errMediaURLRequired = fmt.Errorf("%w: mediaUrl is required", ErrMediaRejected)

// RealManager is the whatsmeow-backed engine: one persisted WhatsApp
// multi-device session per gateway instance. It satisfies the same method
// surface as the simulated Manager, so the HTTP router and the .NET side are
// identical in both modes (see cmd/server/main.go's ENGINE_MODE).
//
// Locking: m.mu guards the instances map, the event queue and every
// realInstance's status/phone/qr/session fields. Each realInstance also has
// opMu, which serializes the slow lifecycle operations (connect, logout,
// session reset) for that one instance without blocking other instances.
// Never acquire opMu while holding m.mu.
type RealManager struct {
	mu        sync.RWMutex
	instances map[string]*realInstance
	store     sessionStore
	fetcher   *mediaFetcher
	events    []Event
	maxEvents int
}

type realInstance struct {
	id          string
	opMu        sync.Mutex
	session     session
	status      string
	phoneNumber string
	lastError   string
	qr          qrState
}

type qrState struct {
	code      string
	expiresAt time.Time
}

// NewRealManager stores sessions as SQLite files under dataDir. logLevel is
// whatsmeow's own log level ("" disables, otherwise DEBUG/INFO/WARN/ERROR).
// deviceName is the label shown under Linked devices on the phone.
func NewRealManager(dataDir, logLevel, deviceName string) *RealManager {
	return newRealManager(newSQLiteSessionStore(dataDir, logLevel, deviceName), newMediaFetcher(allowPublicOnly))
}

func newRealManager(store sessionStore, fetcher *mediaFetcher) *RealManager {
	return &RealManager{
		instances: make(map[string]*realInstance),
		store:     store,
		fetcher:   fetcher,
		maxEvents: defaultMaxQueuedEvents,
	}
}

// RestoreSessions loads every instance persisted on disk and reconnects the
// ones that are paired, so a restarted engine comes back online without the
// gateway having to call /connect for each instance. Unpaired leftovers are
// loaded (status Created) but not connected, since connecting them would
// only start an unattended QR flow.
func (m *RealManager) RestoreSessions() {
	ids, err := m.store.List()
	if err != nil {
		log.Printf("session restore: listing sessions failed: %v", err)
		return
	}
	restored := 0
	for _, id := range ids {
		if err := m.CreateInstance(id); err != nil {
			log.Printf("session restore: instance %s could not be loaded: %v", id, err)
			continue
		}
		state, err := m.get(id)
		if err != nil || state.currentSession(m).OwnJID().IsEmpty() {
			continue
		}
		if err := m.Connect(id); err != nil {
			log.Printf("session restore: instance %s failed to reconnect: %v", id, err)
			continue
		}
		restored++
	}
	log.Printf("session restore: %d session(s) on disk, %d paired session(s) reconnecting", len(ids), restored)
}

// CreateInstance is idempotent, like the simulated Manager's.
func (m *RealManager) CreateInstance(id string) error {
	if err := validateInstanceID(id); err != nil {
		return err
	}
	m.mu.Lock()
	defer m.mu.Unlock()
	if _, ok := m.instances[id]; ok {
		return nil
	}
	sess, err := m.store.Open(id)
	if err != nil {
		return err
	}
	state := &realInstance{id: id, status: StatusCreated}
	if jid := sess.OwnJID(); !jid.IsEmpty() {
		state.status = StatusDisconnected
		state.phoneNumber = jid.User
	}
	m.attachLocked(state, sess)
	m.instances[id] = state
	return nil
}

// attachLocked installs sess as the instance's live session. Event handlers
// carry the session they were registered on, so callbacks still in flight
// from a session that has since been replaced (logout/reset) are ignored.
func (m *RealManager) attachLocked(state *realInstance, sess session) {
	state.session = sess
	sess.AddEventHandler(func(evt any) { m.handleEvent(state, sess, evt) })
}

func (s *realInstance) currentSession(m *RealManager) session {
	m.mu.RLock()
	defer m.mu.RUnlock()
	return s.session
}

// Connect starts (or resumes) the instance's WhatsApp connection. For an
// unpaired device it opens a QR channel first; codes then appear on GetQR as
// whatsmeow rotates them. Calling Connect while a connection or QR flow is
// already active is a no-op.
func (m *RealManager) Connect(id string) error {
	state, err := m.get(id)
	if err != nil {
		return err
	}
	state.opMu.Lock()
	defer state.opMu.Unlock()

	sess := state.currentSession(m)
	if sess.IsConnected() {
		return nil
	}

	if sess.OwnJID().IsEmpty() {
		qrChan, err := sess.GetQRChannel(context.Background())
		if err != nil {
			m.update(state, sess, func() { state.status, state.lastError = StatusError, err.Error() })
			return fmt.Errorf("open QR channel: %w", err)
		}
		go m.consumeQR(state, sess, qrChan)
	}

	m.update(state, sess, func() {
		state.status, state.lastError, state.qr = StatusConnecting, "", qrState{}
	})
	if err := sess.Connect(); err != nil {
		m.update(state, sess, func() { state.status, state.lastError = StatusError, err.Error() })
		return fmt.Errorf("connect: %w", err)
	}
	return nil
}

func (m *RealManager) consumeQR(state *realInstance, sess session, qrChan <-chan whatsmeow.QRChannelItem) {
	for item := range qrChan {
		switch item.Event {
		case whatsmeow.QRChannelEventCode:
			m.update(state, sess, func() {
				state.status = StatusQrRequired
				state.qr = qrState{code: item.Code, expiresAt: time.Now().UTC().Add(item.Timeout)}
			})
		case whatsmeow.QRChannelSuccess.Event:
			// PairSuccess/Connected events drive the status from here.
			m.update(state, sess, func() { state.qr = qrState{} })
		case whatsmeow.QRChannelTimeout.Event:
			m.update(state, sess, func() {
				if state.status == StatusQrRequired || state.status == StatusConnecting {
					state.status = StatusDisconnected
				}
				state.qr = qrState{}
				state.lastError = "QR code expired before it was scanned; call connect again"
			})
		case whatsmeow.QRChannelEventPasskeyRequest, whatsmeow.QRChannelEventPasskeyResponse:
			log.Printf("instance %s: pairing requested a passkey step, which this engine does not support", state.id)
		default:
			reason := item.Event
			if item.Error != nil {
				reason = item.Error.Error()
			}
			log.Printf("instance %s: pairing failed: %s", state.id, reason)
			m.update(state, sess, func() {
				state.status, state.lastError, state.qr = StatusError, "pairing failed: "+reason, qrState{}
			})
		}
	}
}

func (m *RealManager) GetQR(id string) (string, time.Time, bool, error) {
	state, err := m.get(id)
	if err != nil {
		return "", time.Time{}, false, err
	}
	m.mu.RLock()
	defer m.mu.RUnlock()
	ready := state.status == StatusQrRequired && state.qr.code != "" && time.Now().Before(state.qr.expiresAt)
	if !ready {
		return "", time.Time{}, false, nil
	}
	return state.qr.code, state.qr.expiresAt, true, nil
}

func (m *RealManager) GetStatus(id string) (string, string, error) {
	state, err := m.get(id)
	if err != nil {
		return "", "", err
	}
	m.mu.RLock()
	defer m.mu.RUnlock()
	return state.status, state.phoneNumber, nil
}

func (m *RealManager) SendText(id, toJID, text string) (string, error) {
	sess, err := m.connected(id)
	if err != nil {
		return "", err
	}
	target, err := parseJID(toJID)
	if err != nil {
		return "", err
	}
	ctx, cancel := context.WithTimeout(context.Background(), sendTimeout)
	defer cancel()
	resp, err := sess.SendMessage(ctx, target, &waE2E.Message{Conversation: proto.String(text)})
	if err != nil {
		return "", mapSendError(err)
	}
	return resp.ID, nil
}

func (m *RealManager) SendMedia(id, toJID string, mediaURL, caption, fileName, mimeType *string, asDocument bool) (string, error) {
	sess, err := m.connected(id)
	if err != nil {
		return "", err
	}
	target, err := parseJID(toJID)
	if err != nil {
		return "", err
	}
	if mediaURL == nil || strings.TrimSpace(*mediaURL) == "" {
		return "", errMediaURLRequired
	}

	ctx, cancel := context.WithTimeout(context.Background(), uploadTimeout)
	defer cancel()
	media, err := m.fetcher.fetch(ctx, *mediaURL)
	if err != nil {
		return "", err
	}
	resolvedMime := resolveMimeType(mimeType, media)
	kind := mediaKind(resolvedMime, asDocument)

	upload, err := sess.Upload(ctx, media.data, kind)
	if err != nil {
		return "", mapSendError(fmt.Errorf("upload media: %w", err))
	}
	message := buildMediaMessage(kind, upload, resolvedMime, caption, documentFileName(fileName, media))

	sendCtx, sendCancel := context.WithTimeout(context.Background(), sendTimeout)
	defer sendCancel()
	resp, err := sess.SendMessage(sendCtx, target, message)
	if err != nil {
		return "", mapSendError(err)
	}
	return resp.ID, nil
}

func documentFileName(explicit *string, media *fetchedMedia) string {
	if explicit != nil && strings.TrimSpace(*explicit) != "" {
		return strings.TrimSpace(*explicit)
	}
	if media.fileName != "" {
		return media.fileName
	}
	return "document"
}

func buildMediaMessage(kind whatsmeow.MediaType, up whatsmeow.UploadResponse, mimeType string, caption *string, fileName string) *waE2E.Message {
	switch kind {
	case whatsmeow.MediaImage:
		return &waE2E.Message{ImageMessage: &waE2E.ImageMessage{
			URL: proto.String(up.URL), DirectPath: proto.String(up.DirectPath), MediaKey: up.MediaKey,
			FileEncSHA256: up.FileEncSHA256, FileSHA256: up.FileSHA256, FileLength: proto.Uint64(up.FileLength),
			Mimetype: proto.String(mimeType), Caption: caption,
		}}
	case whatsmeow.MediaVideo:
		return &waE2E.Message{VideoMessage: &waE2E.VideoMessage{
			URL: proto.String(up.URL), DirectPath: proto.String(up.DirectPath), MediaKey: up.MediaKey,
			FileEncSHA256: up.FileEncSHA256, FileSHA256: up.FileSHA256, FileLength: proto.Uint64(up.FileLength),
			Mimetype: proto.String(mimeType), Caption: caption,
		}}
	case whatsmeow.MediaAudio:
		// WhatsApp audio messages have no caption field.
		return &waE2E.Message{AudioMessage: &waE2E.AudioMessage{
			URL: proto.String(up.URL), DirectPath: proto.String(up.DirectPath), MediaKey: up.MediaKey,
			FileEncSHA256: up.FileEncSHA256, FileSHA256: up.FileSHA256, FileLength: proto.Uint64(up.FileLength),
			Mimetype: proto.String(mimeType),
		}}
	default:
		return &waE2E.Message{DocumentMessage: &waE2E.DocumentMessage{
			URL: proto.String(up.URL), DirectPath: proto.String(up.DirectPath), MediaKey: up.MediaKey,
			FileEncSHA256: up.FileEncSHA256, FileSHA256: up.FileSHA256, FileLength: proto.Uint64(up.FileLength),
			Mimetype: proto.String(mimeType), Caption: caption, FileName: proto.String(fileName), Title: proto.String(fileName),
		}}
	}
}

// mapSendError turns whatsmeow "no usable connection" errors into
// ErrNotConnected (HTTP 409, permanent for this attempt); everything else
// stays a generic error (HTTP 500), which the gateway treats as transient.
func mapSendError(err error) error {
	if errors.Is(err, whatsmeow.ErrNotConnected) || errors.Is(err, whatsmeow.ErrNotLoggedIn) {
		return fmt.Errorf("%w: %v", ErrNotConnected, err)
	}
	return err
}

// Logout unlinks the device from the phone (best effort: if WhatsApp can not
// be reached, the local session is still wiped) and replaces the instance
// session with a brand-new, unpaired one. Re-pairing therefore always starts
// from a fresh whatsmeow client and device store, never from a client object
// that has already been logged out.
func (m *RealManager) Logout(id string) error {
	state, err := m.get(id)
	if err != nil {
		return err
	}
	state.opMu.Lock()
	defer state.opMu.Unlock()

	sess := state.currentSession(m)
	if !sess.OwnJID().IsEmpty() && sess.IsConnected() {
		ctx, cancel := context.WithTimeout(context.Background(), logoutTimeout)
		err := sess.Logout(ctx)
		cancel()
		if err != nil {
			log.Printf("instance %s: remote logout failed, wiping local session anyway: %v", id, err)
		}
	}
	return m.resetSessionLocked(state, sess, "")
}

// resetSessionLocked closes and deletes the persisted session and attaches
// a fresh, unpaired one with status LoggedOut. Caller holds opMu.
func (m *RealManager) resetSessionLocked(state *realInstance, old session, reason string) error {
	if state.currentSession(m) != old {
		return nil // already replaced by a concurrent reset
	}
	_ = old.Close()
	if err := m.store.Delete(state.id); err != nil {
		log.Printf("instance %s: deleting session files failed: %v", state.id, err)
	}
	fresh, err := m.store.Open(state.id)

	m.mu.Lock()
	defer m.mu.Unlock()
	if err != nil {
		// Forget the instance entirely; the gateway calls create before
		// every connect, which retries opening the store.
		delete(m.instances, state.id)
		return fmt.Errorf("reopen session store: %w", err)
	}
	m.attachLocked(state, fresh)
	state.status, state.phoneNumber, state.lastError, state.qr = StatusLoggedOut, "", reason, qrState{}
	return nil
}

func (m *RealManager) DequeueEvents(take int) []Event {
	m.mu.Lock()
	defer m.mu.Unlock()
	if take <= 0 || len(m.events) == 0 {
		return []Event{}
	}
	if take > len(m.events) {
		take = len(m.events)
	}
	result := append([]Event(nil), m.events[:take]...)
	m.events = m.events[take:]
	return result
}

// get returns a loaded instance, lazily loading one that exists on disk but
// not in memory (defensive: RestoreSessions normally loads them all).
func (m *RealManager) get(id string) (*realInstance, error) {
	if err := validateInstanceID(id); err != nil {
		return nil, err
	}
	m.mu.RLock()
	state, ok := m.instances[id]
	m.mu.RUnlock()
	if ok {
		return state, nil
	}
	ids, err := m.store.List()
	if err != nil {
		return nil, err
	}
	for _, existing := range ids {
		if existing != id {
			continue
		}
		if err := m.CreateInstance(id); err != nil {
			return nil, err
		}
		m.mu.RLock()
		defer m.mu.RUnlock()
		if state, ok := m.instances[id]; ok {
			return state, nil
		}
	}
	return nil, ErrInstanceNotFound
}

func (m *RealManager) connected(id string) (session, error) {
	state, err := m.get(id)
	if err != nil {
		return nil, err
	}
	m.mu.RLock()
	sess, status := state.session, state.status
	m.mu.RUnlock()
	if status != StatusConnected || !sess.IsLoggedIn() {
		return nil, ErrNotConnected
	}
	return sess, nil
}

// update applies fn under m.mu, but only if sess is still the live session
// of the instance; stale callbacks from a replaced session are dropped.
func (m *RealManager) update(state *realInstance, sess session, fn func()) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if state.session == sess {
		fn()
	}
}

func (m *RealManager) handleEvent(state *realInstance, sess session, evt any) {
	switch event := evt.(type) {
	case *events.PairSuccess:
		m.update(state, sess, func() {
			state.status, state.phoneNumber, state.qr = StatusConnecting, event.ID.User, qrState{}
		})
	case *events.Connected:
		phone := sess.OwnJID().User
		m.update(state, sess, func() {
			state.status, state.phoneNumber, state.lastError, state.qr = StatusConnected, phone, "", qrState{}
		})
	case *events.Disconnected:
		// whatsmeow reconnects by itself after an unexpected disconnect and
		// emits Connected again; QR-flow disconnects are handled by consumeQR.
		m.update(state, sess, func() {
			if state.status == StatusConnected || state.status == StatusConnecting {
				state.status = StatusDisconnected
			}
		})
	case *events.StreamReplaced:
		log.Printf("instance %s: session was opened elsewhere (stream replaced); not reconnecting", state.id)
		m.update(state, sess, func() {
			state.status, state.lastError = StatusDisconnected, "session was opened by another client"
		})
	case *events.LoggedOut:
		// Unlinked from the phone (or by WhatsApp). The stored keys are now
		// useless; reset to a fresh session so the next connect shows a QR.
		// Runs off the event goroutine because resetting closes this client.
		reason := "logged out from the phone: " + event.Reason.String()
		log.Printf("instance %s: %s", state.id, reason)
		go func() {
			state.opMu.Lock()
			defer state.opMu.Unlock()
			if err := m.resetSessionLocked(state, sess, reason); err != nil {
				log.Printf("instance %s: session reset after logout failed: %v", state.id, err)
			}
		}()
	case *events.ConnectFailure:
		reason := fmt.Sprintf("connect failure: %s %s", event.Reason.String(), event.Message)
		log.Printf("instance %s: %s", state.id, reason)
		m.update(state, sess, func() { state.status, state.lastError = StatusError, reason })
	case *events.TemporaryBan:
		log.Printf("instance %s: temporary ban: %s", state.id, event.String())
		m.update(state, sess, func() { state.status, state.lastError = StatusError, "temporary ban: "+event.String() })
	case *events.ClientOutdated:
		log.Printf("instance %s: WhatsApp rejected this client version; update go.mau.fi/whatsmeow", state.id)
		m.update(state, sess, func() { state.status, state.lastError = StatusError, "client outdated" })
	case *events.Message:
		m.pushMessageEvent(state, sess, event)
	}
}

// inboundMessage is the "message.received" payload. fromJid, messageId, text
// and type are what the .NET EngineEventProcessor reads; the rest is extra
// context for webhook consumers.
type inboundMessage struct {
	MessageID string `json:"messageId"`
	FromJID   string `json:"fromJid"`
	SenderJID string `json:"senderJid"`
	ChatJID   string `json:"chatJid"`
	IsGroup   bool   `json:"isGroup"`
	PushName  string `json:"pushName,omitempty"`
	Text      string `json:"text"`
	Type      string `json:"type"`
}

// convertMessage maps a whatsmeow message event to the gateway payload.
// It returns false for things that are not inbound user content: our own
// messages (sent from the phone or this engine), status updates, and
// protocol/reaction/receipt-style messages with nothing to show.
func convertMessage(evt *events.Message) (inboundMessage, bool) {
	info := evt.Info
	if info.IsFromMe || evt.Message == nil || info.Chat.Server == types.BroadcastServer {
		return inboundMessage{}, false
	}

	msg := evt.Message
	var kind, text string
	switch {
	case msg.GetConversation() != "":
		kind, text = "Text", msg.GetConversation()
	case msg.GetExtendedTextMessage() != nil:
		kind, text = "Text", msg.GetExtendedTextMessage().GetText()
	case msg.GetImageMessage() != nil:
		kind, text = "Image", msg.GetImageMessage().GetCaption()
	case msg.GetVideoMessage() != nil:
		kind, text = "Video", msg.GetVideoMessage().GetCaption()
	case msg.GetDocumentMessage() != nil:
		doc := msg.GetDocumentMessage()
		kind, text = "Document", doc.GetCaption()
		if text == "" {
			text = doc.GetFileName()
		}
	case msg.GetAudioMessage() != nil:
		kind = "Document" // the gateway has no Audio message type
	case msg.GetStickerMessage() != nil:
		kind = "Image"
	default:
		return inboundMessage{}, false
	}

	// Prefer phone-number JIDs: WhatsApp increasingly addresses senders by
	// LID (user@lid), which the gateway send API can not target.
	sender := info.Sender
	if sender.Server == types.HiddenUserServer && !info.SenderAlt.IsEmpty() {
		sender = info.SenderAlt
	}
	sender = sender.ToNonAD()
	chat := info.Chat.ToNonAD()
	from := chat // where a reply goes: the group, for group messages
	if !info.IsGroup {
		from = sender
	}

	return inboundMessage{
		MessageID: info.ID,
		FromJID:   from.String(),
		SenderJID: sender.String(),
		ChatJID:   chat.String(),
		IsGroup:   info.IsGroup,
		PushName:  info.PushName,
		Text:      text,
		Type:      kind,
	}, true
}

func (m *RealManager) pushMessageEvent(state *realInstance, sess session, event *events.Message) {
	converted, ok := convertMessage(event)
	if !ok {
		return
	}
	payload, err := json.Marshal(converted)
	if err != nil {
		return
	}
	occurredAt := event.Info.Timestamp.UTC()
	if event.Info.Timestamp.IsZero() {
		occurredAt = time.Now().UTC()
	}

	m.mu.Lock()
	defer m.mu.Unlock()
	if state.session != sess {
		return
	}
	if len(m.events) >= m.maxEvents {
		log.Printf("event queue full (%d); dropping oldest event. Is the gateway polling /internal/events?", m.maxEvents)
		m.events = m.events[1:]
	}
	m.events = append(m.events, Event{
		ID: uuid.NewString(), InstanceID: state.id, Type: "message.received", Payload: payload, OccurredAt: occurredAt,
	})
}

func validateInstanceID(id string) error {
	if _, err := uuid.Parse(id); err != nil {
		return ErrInvalidInstance
	}
	return nil
}
