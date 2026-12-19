package engine

import (
	"context"
	"errors"
	"fmt"
	"io"
	"mime"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"path"
	"strings"
	"syscall"
	"time"

	"go.mau.fi/whatsmeow"
	"go.mau.fi/whatsmeow/types"
)

const maxMediaBytes = 50 << 20

var (
	ErrInvalidJID      = errors.New("invalid WhatsApp JID")
	ErrInvalidInstance = errors.New("invalid instance id")
	// ErrMediaRejected marks media failures that retrying the identical
	// request will never fix (bad URL, disallowed address, too large, the
	// origin answering 4xx). The router maps it to 400 so the gateway marks
	// the message Failed instead of scheduling a retry.
	ErrMediaRejected = errors.New("media rejected")
)

// parseJID accepts either a full JID ("923001234567@s.whatsapp.net",
// "1203...@g.us") or the gateway's digits-only phone format
// ("923001234567" / "+923001234567"), which is what the public API
// validators allow and what MessageService passes straight through.
func parseJID(raw string) (types.JID, error) {
	raw = strings.TrimSpace(raw)
	if !strings.Contains(raw, "@") {
		digits := strings.TrimPrefix(raw, "+")
		if len(digits) < 6 || len(digits) > 20 || strings.Trim(digits, "0123456789") != "" {
			return types.JID{}, ErrInvalidJID
		}
		return types.NewJID(digits, types.DefaultUserServer), nil
	}
	jid, err := types.ParseJID(raw)
	if err != nil || jid.User == "" || jid.Server == "" {
		return types.JID{}, ErrInvalidJID
	}
	return jid, nil
}

// Keep this policy aligned with src/WhatsAppGateway.Application/Common/SsrfGuard.cs.
// disallowedPrefixes are non-public ranges netip.Addr's own predicates
// don't already cover (loopback/private/link-local/multicast/unspecified
// are checked separately in isPublicAddr).
var disallowedPrefixes = []netip.Prefix{
	netip.MustParsePrefix("0.0.0.0/8"),
	netip.MustParsePrefix("100.64.0.0/10"), // carrier-grade NAT
	netip.MustParsePrefix("192.0.0.0/24"),
	netip.MustParsePrefix("192.0.2.0/24"),
	netip.MustParsePrefix("198.18.0.0/15"),
	netip.MustParsePrefix("198.51.100.0/24"),
	netip.MustParsePrefix("203.0.113.0/24"),
	netip.MustParsePrefix("240.0.0.0/4"),
	netip.MustParsePrefix("64:ff9b::/96"), // NAT64 can address IPv4 internals
	netip.MustParsePrefix("2001:db8::/32"),
	netip.MustParsePrefix("fec0::/10"),
}

var compatibleIPv4 = netip.MustParsePrefix("::/96")
var sixToFour = netip.MustParsePrefix("2002::/16")

func isPublicAddr(addr netip.Addr) bool {
	addr = addr.Unmap()
	if !addr.IsValid() || addr.IsLoopback() || addr.IsPrivate() || addr.IsUnspecified() ||
		addr.IsLinkLocalUnicast() || addr.IsLinkLocalMulticast() || addr.IsInterfaceLocalMulticast() ||
		addr.IsMulticast() {
		return false
	}
	if compatibleIPv4.Contains(addr) {
		b := addr.As16()
		return isPublicAddr(netip.AddrFrom4([4]byte(b[12:16])))
	}
	if sixToFour.Contains(addr) {
		b := addr.As16()
		return isPublicAddr(netip.AddrFrom4([4]byte(b[2:6])))
	}
	for _, prefix := range disallowedPrefixes {
		if prefix.Contains(addr) {
			return false
		}
	}
	return true
}

// mediaFetcher downloads outbound media. The SSRF check runs inside the
// dialer's Control hook — i.e. against the exact IP each TCP connection is
// about to be made to, after DNS resolution, for every address tried and
// every redirect hop. A look-then-connect check (resolve, validate, then let
// http.Client resolve again) can be bypassed by DNS rebinding; this cannot.
type mediaFetcher struct {
	client   *http.Client
	maxBytes int64
}

// allowPublicOnly is the production dial policy.
func allowPublicOnly(target netip.AddrPort) bool { return isPublicAddr(target.Addr()) }

func newMediaFetcher(allow func(netip.AddrPort) bool) *mediaFetcher {
	dialer := &net.Dialer{
		Timeout: 10 * time.Second,
		Control: func(_, address string, _ syscall.RawConn) error {
			target, err := netip.ParseAddrPort(address)
			if err != nil || !allow(target) {
				return fmt.Errorf("%w: mediaUrl targets a disallowed network address", ErrMediaRejected)
			}
			return nil
		},
	}
	transport := &http.Transport{
		Proxy:                 nil, // a proxy would make the dial-time check meaningless
		DialContext:           dialer.DialContext,
		TLSHandshakeTimeout:   10 * time.Second,
		ResponseHeaderTimeout: 30 * time.Second,
		MaxIdleConns:          10,
		IdleConnTimeout:       60 * time.Second,
	}
	return &mediaFetcher{
		maxBytes: maxMediaBytes,
		client: &http.Client{
			Transport: transport,
			Timeout:   2 * time.Minute,
			CheckRedirect: func(req *http.Request, via []*http.Request) error {
				if len(via) >= 5 {
					return fmt.Errorf("%w: too many redirects", ErrMediaRejected)
				}
				if req.URL.Scheme != "http" && req.URL.Scheme != "https" {
					return fmt.Errorf("%w: redirect to a non-HTTP(S) URL", ErrMediaRejected)
				}
				return nil
			},
		},
	}
}

type fetchedMedia struct {
	data        []byte
	contentType string // from the response header, may be empty
	fileName    string // last URL path segment, may be empty
}

func (f *mediaFetcher) fetch(ctx context.Context, rawURL string) (*fetchedMedia, error) {
	u, err := url.ParseRequestURI(strings.TrimSpace(rawURL))
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Hostname() == "" {
		return nil, fmt.Errorf("%w: mediaUrl must be an absolute HTTP(S) URL", ErrMediaRejected)
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, u.String(), nil)
	if err != nil {
		return nil, fmt.Errorf("%w: mediaUrl request is invalid", ErrMediaRejected)
	}
	response, err := f.client.Do(request)
	if err != nil {
		if errors.Is(err, ErrMediaRejected) {
			return nil, err
		}
		return nil, fmt.Errorf("download media: %w", err)
	}
	defer response.Body.Close()

	switch {
	case response.StatusCode >= 400 && response.StatusCode < 500:
		return nil, fmt.Errorf("%w: media download returned HTTP %d", ErrMediaRejected, response.StatusCode)
	case response.StatusCode < 200 || response.StatusCode >= 300:
		return nil, fmt.Errorf("media download returned HTTP %d", response.StatusCode)
	}
	if response.ContentLength > f.maxBytes {
		return nil, fmt.Errorf("%w: media exceeds the %d MiB limit", ErrMediaRejected, f.maxBytes>>20)
	}
	data, err := io.ReadAll(io.LimitReader(response.Body, f.maxBytes+1))
	if err != nil {
		return nil, fmt.Errorf("read media response: %w", err)
	}
	if int64(len(data)) > f.maxBytes {
		return nil, fmt.Errorf("%w: media exceeds the %d MiB limit", ErrMediaRejected, f.maxBytes>>20)
	}
	if len(data) == 0 {
		return nil, fmt.Errorf("%w: media is empty", ErrMediaRejected)
	}

	name := path.Base(response.Request.URL.Path)
	if name == "/" || name == "." {
		name = ""
	}
	return &fetchedMedia{data: data, contentType: response.Header.Get("Content-Type"), fileName: name}, nil
}

// resolveMimeType picks, in order: the caller's explicit mimeType, the
// origin's Content-Type (unless it's the uninformative octet-stream), then
// content sniffing.
func resolveMimeType(explicit *string, media *fetchedMedia) string {
	if explicit != nil && strings.TrimSpace(*explicit) != "" {
		return strings.TrimSpace(*explicit)
	}
	if media.contentType != "" {
		if parsed, _, err := mime.ParseMediaType(media.contentType); err == nil && parsed != "application/octet-stream" {
			return parsed
		}
	}
	sniffed, _, _ := mime.ParseMediaType(http.DetectContentType(media.data))
	return sniffed
}

// mediaKind decides how WhatsApp should render the attachment. asDocument
// always wins (the gateway's /messages/document endpoint); otherwise the
// MIME type decides, falling back to document for anything WhatsApp can't
// show inline.
func mediaKind(mimeType string, asDocument bool) whatsmeow.MediaType {
	if asDocument {
		return whatsmeow.MediaDocument
	}
	switch {
	case strings.HasPrefix(mimeType, "image/"):
		return whatsmeow.MediaImage
	case strings.HasPrefix(mimeType, "video/"):
		return whatsmeow.MediaVideo
	case strings.HasPrefix(mimeType, "audio/"):
		return whatsmeow.MediaAudio
	default:
		return whatsmeow.MediaDocument
	}
}
