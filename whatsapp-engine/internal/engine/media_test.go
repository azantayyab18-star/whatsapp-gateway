package engine

import (
	"context"
	"errors"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"

	"github.com/google/uuid"
	"go.mau.fi/whatsmeow"
)

func TestParseJID(t *testing.T) {
	valid := map[string]string{
		"923001234567":                "923001234567@s.whatsapp.net",
		" +923001234567 ":             "923001234567@s.whatsapp.net",
		"923001234567@s.whatsapp.net": "923001234567@s.whatsapp.net",
		"120363000000000000@g.us":     "120363000000000000@g.us",
	}
	for in, want := range valid {
		jid, err := parseJID(in)
		if err != nil || jid.String() != want {
			t.Errorf("parseJID(%q) = %q, %v; want %q", in, jid.String(), err, want)
		}
	}
	for _, in := range []string{"", "abc", "92-300", "123", "@s.whatsapp.net", "923001234567@"} {
		if _, err := parseJID(in); !errors.Is(err, ErrInvalidJID) {
			t.Errorf("parseJID(%q) err = %v, want ErrInvalidJID", in, err)
		}
	}
}

func TestIsPublicAddr(t *testing.T) {
	blocked := []string{
		"127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.169.254", "0.0.0.0",
		"100.64.0.1", "224.0.0.1", "::1", "fe80::1", "fc00::1", "::ffff:127.0.0.1", "::ffff:10.0.0.1", "64:ff9b::a00:1",
	}
	for _, raw := range blocked {
		if isPublicAddr(netip.MustParseAddr(raw)) {
			t.Errorf("%s must be blocked", raw)
		}
	}
	for _, raw := range []string{"8.8.8.8", "157.240.1.1", "2a03:2880::1"} {
		if !isPublicAddr(netip.MustParseAddr(raw)) {
			t.Errorf("%s must be allowed", raw)
		}
	}
}

// The default fetcher must refuse a loopback server even though the URL
// itself looks harmless: the check runs on the dialed IP, not on the URL.
func TestMediaFetcher_BlocksPrivateAddressAtDialTime(t *testing.T) {
	hit := false
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { hit = true }))
	defer server.Close()

	for _, u := range []string{server.URL + "/a.png", strings.Replace(server.URL, "127.0.0.1", "localhost", 1) + "/a.png"} {
		_, err := newMediaFetcher(allowPublicOnly).fetch(context.Background(), u)
		if !errors.Is(err, ErrMediaRejected) || !strings.Contains(err.Error(), "disallowed network address") {
			t.Fatalf("fetch(%s) err = %v, want disallowed-address rejection", u, err)
		}
	}
	if hit {
		t.Fatal("request reached the private server")
	}
}

// A public-looking first hop that redirects to an internal address must be
// stopped too, since every redirect hop is a new dial.
func TestMediaFetcher_BlocksRedirectToPrivateAddress(t *testing.T) {
	internal := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { _, _ = w.Write([]byte("secret")) }))
	defer internal.Close()
	front := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, internal.URL+"/metadata", http.StatusFound)
	}))
	defer front.Close()

	// Treat only the front server as "public"; the internal one is not.
	frontAddr := netip.MustParseAddrPort(strings.TrimPrefix(front.URL, "http://"))
	fetcher := newMediaFetcher(func(target netip.AddrPort) bool { return target == frontAddr })

	_, err := fetcher.fetch(context.Background(), front.URL+"/a.png")
	if !errors.Is(err, ErrMediaRejected) {
		t.Fatalf("err = %v, want ErrMediaRejected", err)
	}
}

func TestMediaFetcher_RejectsBadURLsAndOversizedMedia(t *testing.T) {
	fetcher := newMediaFetcher(func(netip.AddrPort) bool { return true })
	for _, u := range []string{"", "ftp://example.com/a", "file:///etc/passwd", "/relative/path", "https://"} {
		if _, err := fetcher.fetch(context.Background(), u); !errors.Is(err, ErrMediaRejected) {
			t.Errorf("fetch(%q) err = %v, want ErrMediaRejected", u, err)
		}
	}

	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write(make([]byte, 2048))
	}))
	defer server.Close()
	fetcher.maxBytes = 1024
	if _, err := fetcher.fetch(context.Background(), server.URL+"/big.bin"); !errors.Is(err, ErrMediaRejected) {
		t.Fatalf("oversized err = %v, want ErrMediaRejected", err)
	}
}

func TestMediaKindAndMime(t *testing.T) {
	cases := map[string]whatsmeow.MediaType{
		"image/jpeg": whatsmeow.MediaImage, "video/mp4": whatsmeow.MediaVideo,
		"audio/ogg": whatsmeow.MediaAudio, "application/pdf": whatsmeow.MediaDocument,
	}
	for mime, want := range cases {
		if got := mediaKind(mime, false); got != want {
			t.Errorf("mediaKind(%q) = %v, want %v", mime, got, want)
		}
	}
	if mediaKind("image/jpeg", true) != whatsmeow.MediaDocument {
		t.Error("asDocument must force a document")
	}

	png := &fetchedMedia{data: []byte("\x89PNG\r\n\x1a\n00000000"), contentType: "application/octet-stream"}
	if got := resolveMimeType(nil, png); got != "image/png" {
		t.Errorf("sniffed mime = %q, want image/png", got)
	}
	explicit := "image/webp"
	if got := resolveMimeType(&explicit, png); got != "image/webp" {
		t.Errorf("explicit mime = %q", got)
	}
	if got := resolveMimeType(nil, &fetchedMedia{data: []byte("x"), contentType: "application/pdf; charset=binary"}); got != "application/pdf" {
		t.Errorf("header mime = %q", got)
	}
}

// Exercises the real whatsmeow SQLite store (no network): a fresh instance
// is unpaired, is listed, survives a reopen, and is fully removed by Delete.
func TestSQLiteSessionStore_Lifecycle(t *testing.T) {
	dir := t.TempDir()
	store := newSQLiteSessionStore(dir, "", "Test Device")
	id := uuid.NewString()

	sess, err := store.Open(id)
	if err != nil {
		t.Fatal(err)
	}
	if !sess.OwnJID().IsEmpty() || sess.IsConnected() {
		t.Fatal("fresh session must be unpaired and disconnected")
	}
	if err := sess.Close(); err != nil {
		t.Fatal(err)
	}

	ids, err := store.List()
	if err != nil || len(ids) != 1 || ids[0] != id {
		t.Fatalf("List = %v, %v", ids, err)
	}

	again, err := store.Open(id)
	if err != nil {
		t.Fatal(err)
	}
	_ = again.Close()

	if err := store.Delete(id); err != nil {
		t.Fatal(err)
	}
	if ids, _ := store.List(); len(ids) != 0 {
		t.Fatalf("after Delete, List = %v", ids)
	}
}
