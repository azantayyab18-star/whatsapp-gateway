package engine

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"go.mau.fi/whatsmeow"
	"go.mau.fi/whatsmeow/proto/waCompanionReg"
	waE2E "go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/store"
	"go.mau.fi/whatsmeow/store/sqlstore"
	"go.mau.fi/whatsmeow/types"
	waLog "go.mau.fi/whatsmeow/util/log"

	// Pure-Go SQLite driver (registers as "sqlite"): no CGO, so the engine
	// builds and runs the same way natively on Windows/macOS/Linux and in
	// the Docker image.
	_ "modernc.org/sqlite"
)

// session is the subset of *whatsmeow.Client that RealManager depends on,
// plus the two store-level operations it needs (own JID, close). It is the
// seam that lets real_manager_test.go exercise RealManager's own logic —
// status transitions, QR handling, event conversion, logout/reset — against
// a fake, without ever opening a real WhatsApp connection.
type session interface {
	Connect() error
	Disconnect()
	IsConnected() bool
	IsLoggedIn() bool
	Logout(ctx context.Context) error
	GetQRChannel(ctx context.Context) (<-chan whatsmeow.QRChannelItem, error)
	SendMessage(ctx context.Context, to types.JID, message *waE2E.Message, extra ...whatsmeow.SendRequestExtra) (whatsmeow.SendResponse, error)
	Upload(ctx context.Context, plaintext []byte, mediaType whatsmeow.MediaType) (whatsmeow.UploadResponse, error)
	AddEventHandler(handler whatsmeow.EventHandler) uint32

	// OwnJID is the paired device's JID, or the empty JID if this session
	// has never been paired (or was logged out).
	OwnJID() types.JID
	// Close disconnects and releases the underlying device store.
	Close() error
}

// sessionStore persists one whatsmeow device per gateway instance.
type sessionStore interface {
	// Open loads (or creates empty) the device store for an instance.
	Open(instanceID string) (session, error)
	// Delete removes everything persisted for an instance. The session
	// must already be closed.
	Delete(instanceID string) error
	// List returns the instance IDs that have something persisted.
	List() ([]string, error)
}

// sqliteSessionStore keeps one SQLite file per instance under dir. One file
// per instance (rather than one shared database) keeps instances fully
// isolated and makes "forget this session" a plain file delete.
type sqliteSessionStore struct {
	dir      string
	logLevel string
}

// deviceName is what the phone shows under Linked devices. The name and
// platform are sent only when a device pairs, so changing them affects new
// pairings, not sessions that are already linked.
func newSQLiteSessionStore(dir, logLevel, deviceName string) *sqliteSessionStore {
	store.SetOSInfo(deviceName, [3]uint32{1, 0, 0})
	// whatsmeow defaults to UNKNOWN, which the phone shows as a question mark.
	store.DeviceProps.PlatformType = waCompanionReg.DeviceProps_DESKTOP.Enum()
	return &sqliteSessionStore{dir: dir, logLevel: logLevel}
}

func (s *sqliteSessionStore) path(instanceID string) string {
	return filepath.Join(s.dir, instanceID+".db")
}

func (s *sqliteSessionStore) Open(instanceID string) (session, error) {
	if err := os.MkdirAll(s.dir, 0o700); err != nil {
		return nil, fmt.Errorf("create session directory: %w", err)
	}
	dsn := "file:" + filepath.ToSlash(s.path(instanceID)) +
		"?_pragma=foreign_keys(1)&_pragma=busy_timeout(10000)&_pragma=journal_mode(WAL)"

	var logger waLog.Logger = waLog.Noop
	if s.logLevel != "" {
		logger = waLog.Stdout("whatsmeow/"+instanceID[:8], s.logLevel, false)
	}

	container, err := sqlstore.New(context.Background(), "sqlite", dsn, logger.Sub("Database"))
	if err != nil {
		return nil, fmt.Errorf("open session store: %w", err)
	}
	device, err := container.GetFirstDevice(context.Background())
	if err != nil {
		_ = container.Close()
		return nil, fmt.Errorf("load session device: %w", err)
	}
	return &whatsmeowSession{Client: whatsmeow.NewClient(device, logger.Sub("Client")), container: container}, nil
}

func (s *sqliteSessionStore) Delete(instanceID string) error {
	var errs []error
	for _, suffix := range []string{"", "-wal", "-shm", "-journal"} {
		if err := os.Remove(s.path(instanceID) + suffix); err != nil && !errors.Is(err, os.ErrNotExist) {
			errs = append(errs, err)
		}
	}
	return errors.Join(errs...)
}

func (s *sqliteSessionStore) List() ([]string, error) {
	entries, err := os.ReadDir(s.dir)
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	var ids []string
	for _, entry := range entries {
		name := entry.Name()
		if entry.IsDir() || !strings.HasSuffix(name, ".db") {
			continue
		}
		id := strings.TrimSuffix(name, ".db")
		if validateInstanceID(id) == nil {
			ids = append(ids, id)
		}
	}
	return ids, nil
}

type whatsmeowSession struct {
	*whatsmeow.Client
	container *sqlstore.Container
}

func (s *whatsmeowSession) OwnJID() types.JID {
	if s.Store == nil || s.Store.ID == nil {
		return types.EmptyJID
	}
	return *s.Store.ID
}

func (s *whatsmeowSession) Close() error {
	s.Disconnect()
	return s.container.Close()
}
