// fennwa talks to WhatsApp for your own account, as a linked device (like WhatsApp Web), through the open
// source library whatsmeow. A program of its own, started by whatsapp.py of the Fenn plugin "Notifications"
// while it is needed; it ends by itself after a few quiet minutes.
//
// It only does what you do: it keeps the chat list for the search, fetches the pictures you see, and sends
// what you send. It never marks anything as read, never shows you as online and never writes on its own.
// JSON lines in, JSON lines out.
package main

import (
	"bufio"
	"context"
	"crypto/rand"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"time"

	"go.mau.fi/whatsmeow"
	"go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/proto/waHistorySync"
	"go.mau.fi/whatsmeow/store"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
	"golang.org/x/sys/windows"
	"google.golang.org/protobuf/proto"
)

const (
	quiet     = 5 * time.Minute    // without a word before it ends
	pictureOK = 7 * 24 * time.Hour // how long a picture is good before it is asked for again
	perMinute = 15                 // more messages than that in a minute isn't somebody typing
)

type msg = map[string]any

var (
	sayLock sync.Mutex
	sayTo   io.Writer = os.Stdout
)

func say(m msg) {
	b, err := json.Marshal(m)
	if err != nil {
		return
	}
	sayLock.Lock()
	defer sayLock.Unlock()
	_, _ = sayTo.Write(append(b, '\n'))
}

func randomBytes(n int) []byte { b := make([]byte, n); _, _ = rand.Read(b); return b }
func randomNumber() uint32     { return binary.LittleEndian.Uint32(randomBytes(4)) }

// What went wrong, for people. Never the error's own text: that can hold numbers and names.
func plain(err error) string {
	switch {
	case errors.Is(err, whatsmeow.ErrNoPermissionInGroup), errors.Is(err, whatsmeow.ErrNotInGroup):
		return "You can\u2019t write in this group"
	case errors.Is(err, whatsmeow.ErrRecipientNotOnWhatsApp):
		return "This number isn\u2019t on WhatsApp any more"
	case errors.Is(err, whatsmeow.ErrServerReturnedError):
		if m := regexp.MustCompile(`\b\d{3}\b`).FindString(err.Error()); m != "" {
			return "WhatsApp refused it (" + m + "). Check your account on the phone before you try again"
		}
		return "WhatsApp refused it. Check your account on the phone before you try again"
	}
	return "WhatsApp didn\u2019t take it"
}

type program struct {
	box      *box
	cli      *whatsmeow.Client
	faces    string
	ctx      context.Context
	mu       sync.Mutex // cli, stopLogin, heard, busy, texts, sentAt, blocked
	stop     context.CancelFunc
	heard    time.Time
	busy     int
	last     map[string]string // newest message of each chat, in memory only
	seen     map[string]string // number of the newest message, so an old one never counts twice
	sentAt   []time.Time
	blocked  string        // why there is no point in connecting: banned for a while, or too old
	news     chan struct{} // the chat list changed
	groupsAt time.Time
	faceLock sync.Mutex
	ready    bool
}

func newProgram(b *box, faces string) *program {
	return &program{box: b, faces: faces, ctx: context.Background(), heard: time.Now(), last: map[string]string{}, seen: map[string]string{}, news: make(chan struct{}, 1)}
}

func (p *program) client() *whatsmeow.Client {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.cli
}

func (p *program) loggedIn() bool {
	var on bool
	p.box.look(func(s *state) { on = s.Device != nil })
	return on
}

// up connects, or waits until that is done.
func (p *program) up() (string, bool) {
	if !p.loggedIn() {
		return "WhatsApp is no longer logged in here", false
	}
	p.mu.Lock()
	if p.blocked != "" {
		defer p.mu.Unlock()
		return p.blocked, false
	}
	var until int64
	p.box.look(func(s *state) { until = s.Until })
	if left := time.Until(time.Unix(until, 0)); until > 0 && left > 0 {
		p.mu.Unlock()
		return restricted(left), false
	}
	if p.cli == nil {
		d := p.box.device()
		if d == nil {
			p.mu.Unlock()
			return "The saved login can\u2019t be read. Log in again", false
		}
		p.cli = whatsmeow.NewClient(d, nil)
		p.cli.AddEventHandler(p.handle)
	}
	cli := p.cli
	p.mu.Unlock()
	if !cli.IsConnected() {
		if err := cli.ConnectContext(p.ctx); err != nil && !errors.Is(err, whatsmeow.ErrAlreadyConnected) {
			return "No connection to WhatsApp", false
		}
	}
	if !cli.WaitForConnection(20 * time.Second) {
		p.mu.Lock()
		defer p.mu.Unlock()
		if p.blocked != "" {
			return p.blocked, false
		}
		return "No connection to WhatsApp", false
	}
	return "", true
}

func (p *program) down() {
	p.mu.Lock()
	cli := p.cli
	p.cli = nil
	p.mu.Unlock()
	if cli != nil {
		cli.Disconnect()
	}
}

// ---- logging in

func (p *program) login() {
	ctx, stop := context.WithTimeout(p.ctx, 6*time.Minute)
	p.mu.Lock()
	if p.stop != nil {
		p.stop()
	}
	p.stop, p.blocked = stop, ""
	p.mu.Unlock()
	defer stop()
	p.down()
	if p.loggedIn() { // a login that was never finished here
		_ = p.box.DeleteDevice(ctx, nil)
	}
	cli := whatsmeow.NewClient(p.box.device(), nil)
	cli.AddEventHandler(p.handle)
	codes, err := cli.GetQRChannel(ctx)
	if err == nil {
		err = cli.ConnectContext(ctx)
	}
	if err != nil {
		say(msg{"is": "failed", "why": "No connection to WhatsApp"})
		return
	}
	p.mu.Lock()
	p.cli = cli
	p.mu.Unlock()
	for c := range codes {
		switch c.Event {
		case whatsmeow.QRChannelEventCode:
			say(msg{"is": "qr", "text": c.Code})
		case whatsmeow.QRChannelSuccess.Event:
			say(msg{"is": "scanned"})
			p.finish(cli)
			return
		default:
			p.down()
			if ctx.Err() == context.Canceled { // the window was closed
				return
			}
			why := "WhatsApp didn\u2019t accept it"
			switch c.Event {
			case whatsmeow.QRChannelTimeout.Event:
				why = "The code wasn\u2019t scanned"
			case whatsmeow.QRChannelClientOutdated.Event:
				why = "WhatsApp wants a newer version. Update this plugin first"
			case whatsmeow.QRChannelEventPasskeyRequest:
				why = "Your account asks for a passkey, which this login can\u2019t do. Use Beeper or your WhatsApp app"
			}
			say(msg{"is": "failed", "why": why})
			return
		}
	}
	p.down()
}

// finish: the phone said yes. WhatsApp connects once more by itself, then sends the chats.
func (p *program) finish(cli *whatsmeow.Client) {
	for i := 0; i < 300 && !cli.IsLoggedIn(); i++ {
		time.Sleep(100 * time.Millisecond)
	}
	if !cli.IsLoggedIn() {
		p.down()
		say(msg{"is": "failed", "why": "The connection ended before the login was finished"})
		return
	}
	if err := p.box.flush(); err != nil {
		p.logout()
		say(msg{"is": "failed", "why": "The login couldn\u2019t be saved on this PC"})
		return
	}
	name := cli.Store.PushName
	if name == "" {
		name = "+" + cli.Store.GetJID().User
	}
	say(msg{"is": "in", "name": name})
	p.groups()
}

func (p *program) logout() {
	left := true
	if _, ok := p.up(); ok {
		ctx, stop := context.WithTimeout(p.ctx, 15*time.Second)
		left = p.client().Logout(ctx) != nil
		stop()
	}
	p.gone(left)
}

// gone: the login has ended, here or on the phone. left: WhatsApp couldn't be told.
func (p *program) gone(left bool) {
	p.down()
	_ = p.box.DeleteDevice(p.ctx, nil)
	p.mu.Lock()
	p.last, p.seen = map[string]string{}, map[string]string{}
	p.mu.Unlock()
	say(msg{"is": "out", "left": left})
}

// ---- what WhatsApp tells

// home is the number a chat is known by here: the phone number if there is one, so a person is there only once.
func (p *program) home(j types.JID) types.JID {
	j = j.ToNonAD()
	if j.Server == types.HiddenUserServer {
		if pn, _ := p.box.GetPNForLID(p.ctx, j); !pn.IsEmpty() {
			return pn.ToNonAD()
		}
	}
	return j
}

func isChat(j types.JID) bool {
	return j.User != "" && (j.Server == types.DefaultUserServer || j.Server == types.HiddenUserServer || j.Server == types.GroupServer) && j.User != "0"
}

func (p *program) change(j types.JID, f func(c *chat)) {
	if !isChat(j) {
		return
	}
	k := p.home(j).String()
	_ = p.box.do(func(s *state) {
		c := s.Chats[k]
		if c == nil {
			c = &chat{}
			s.Chats[k] = c
		}
		f(c)
	})
	p.tell()
}

func (p *program) tell() {
	select {
	case p.news <- struct{}{}:
	default:
	}
}

func (p *program) handle(e any) {
	switch v := e.(type) {
	case *events.HistorySync:
		p.history(v.Data)
	case *events.Message:
		p.message(v)
	case *events.Receipt:
		if v.Type == types.ReceiptTypeReadSelf || v.Type == types.ReceiptTypePlayedSelf || (v.IsFromMe && v.Type == types.ReceiptTypeRead) {
			p.change(v.Chat, func(c *chat) { c.Unread, c.Marked = 0, false })
		}
	case *events.MarkChatAsRead:
		read := v.Action.GetRead()
		p.change(v.JID, func(c *chat) {
			c.Marked = !read
			if read {
				c.Unread = 0
			}
		})
	case *events.Pin:
		p.change(v.JID, func(c *chat) { c.Pinned = v.Action.GetPinned() })
	case *events.Archive:
		p.change(v.JID, func(c *chat) { c.Archived = v.Action.GetArchived() })
	case *events.DeleteChat:
		k := p.home(v.JID).String()
		_ = p.box.do(func(s *state) { delete(s.Chats, k) })
		p.tell()
	case *events.GroupInfo:
		if v.Name == nil && v.Announce == nil && v.Ephemeral == nil {
			return
		}
		p.change(v.JID, func(c *chat) {
			if v.Name != nil {
				c.Name = v.Name.Name
			}
			if v.Ephemeral != nil {
				c.Expires = v.Ephemeral.DisappearingTimer
			}
		})
		if v.Announce != nil {
			p.mu.Lock()
			p.groupsAt = time.Time{} // who may write now: asked for again the next time
			p.mu.Unlock()
		}
	case *events.JoinedGroup:
		p.group(&v.GroupInfo)
	case *events.Contact, *events.PushName, *events.BusinessName, *events.OfflineSyncCompleted, *events.AppStateSyncComplete:
		p.tell()
	case *events.LoggedOut:
		if v.Reason == events.ConnectFailureMainDeviceGone || v.Reason == events.ConnectFailureUnknownLogout {
			say(msg{"is": "trouble", "what": "login", "why": "WhatsApp ended the login. Look at your phone: the account may be locked"})
		}
		p.gone(false)
	case *events.TemporaryBan:
		_ = p.box.do(func(s *state) { s.Until = time.Now().Add(max(v.Expire, time.Hour)).Unix() })
		p.block(restricted(v.Expire))
	case *events.ClientOutdated:
		p.block("WhatsApp wants a newer version. Update this plugin first")
	case *events.ConnectFailure:
		p.block("WhatsApp refused the connection. Use the WhatsApp app for now")
	case *events.StreamReplaced:
		p.block("This login is in use somewhere else")
	}
}

func restricted(d time.Duration) string {
	return "WhatsApp has restricted your account for " + span(d) + ". Nothing is sent from here until then"
}

func span(d time.Duration) string {
	if h := int(d.Hours() + 0.99); h > 48 {
		return fmt.Sprintf("%d days", (h+23)/24)
	} else if h > 1 {
		return fmt.Sprintf("%d hours", h)
	}
	return "an hour"
}

// block: no more tries. This program ends soon, and the next one may look again.
func (p *program) block(why string) {
	p.mu.Lock()
	p.blocked = why
	p.mu.Unlock()
	say(msg{"is": "trouble", "what": "blocked", "why": why})
}

func body(m *waE2E.Message) (string, *waE2E.ContextInfo) {
	switch {
	case m == nil:
	case m.GetConversation() != "":
		return m.GetConversation(), nil
	case m.ExtendedTextMessage != nil:
		return m.ExtendedTextMessage.GetText(), m.ExtendedTextMessage.ContextInfo
	case m.ImageMessage != nil:
		return first(m.ImageMessage.GetCaption(), "Photo"), m.ImageMessage.ContextInfo
	case m.VideoMessage != nil:
		return first(m.VideoMessage.GetCaption(), "Video"), m.VideoMessage.ContextInfo
	case m.PtvMessage != nil:
		return "Video", m.PtvMessage.ContextInfo
	case m.AudioMessage != nil:
		if m.AudioMessage.GetPTT() {
			return "Voice message", m.AudioMessage.ContextInfo
		}
		return "Audio", m.AudioMessage.ContextInfo
	case m.StickerMessage != nil:
		return "Sticker", m.StickerMessage.ContextInfo
	case m.DocumentMessage != nil:
		return "Document", m.DocumentMessage.ContextInfo
	case m.LocationMessage != nil, m.LiveLocationMessage != nil:
		return "Location", nil
	case m.ContactMessage != nil, m.ContactsArrayMessage != nil:
		return "Contact", nil
	case m.PollCreationMessage != nil, m.PollCreationMessageV2 != nil, m.PollCreationMessageV3 != nil:
		return "Poll", nil
	case m.ViewOnceMessage != nil, m.ViewOnceMessageV2 != nil, m.ViewOnceMessageV2Extension != nil:
		return "View once message", nil
	case m.EphemeralMessage != nil:
		return body(m.EphemeralMessage.Message)
	case m.DocumentWithCaptionMessage != nil:
		return body(m.DocumentWithCaptionMessage.Message)
	}
	return "", nil // reactions, votes, edits, keys: no new message
}

func first(all ...string) string {
	for _, s := range all {
		if s != "" {
			return s
		}
	}
	return ""
}

func line(text string, mine bool) string {
	t := strings.Join(strings.Fields(text), " ")
	if t != "" && mine {
		t = "You: " + t
	}
	if r := []rune(t); len(r) > 160 {
		t = string(r[:160])
	}
	return t
}

func (p *program) message(v *events.Message) {
	if pm := v.Message.GetProtocolMessage(); pm != nil {
		if pm.GetType() == waE2E.ProtocolMessage_EPHEMERAL_SETTING {
			p.change(v.Info.Chat, func(c *chat) { c.Expires = pm.GetEphemeralExpiration() })
		}
		return
	}
	text, info := body(v.Message)
	if text == "" || !isChat(v.Info.Chat) || v.Info.IsIncomingBroadcast() {
		return
	}
	k := p.home(v.Info.Chat).String()
	p.mu.Lock()
	twice := p.seen[k] == v.Info.ID
	p.seen[k] = v.Info.ID
	p.mu.Unlock()
	at := v.Info.Timestamp.Unix()
	newest := false
	p.change(v.Info.Chat, func(c *chat) {
		if newest = at >= c.Time; newest {
			c.Time = at
		}
		if v.Info.IsFromMe {
			c.Unread, c.Marked = 0, false
		} else if !twice {
			c.Unread++
		}
		if info != nil && info.Expiration != nil {
			c.Expires = info.GetExpiration()
		}
	})
	if newest {
		p.mu.Lock()
		p.last[k] = line(text, v.Info.IsFromMe)
		p.mu.Unlock()
	}
}

// history: what the phone sends right after the login. Only the chats and the newest line of each are used.
func (p *program) history(h *waHistorySync.HistorySync) {
	for _, c := range h.GetConversations() {
		j, err := types.ParseJID(c.GetID())
		if err != nil || !isChat(j) || c.GetIsParentGroup() {
			continue
		}
		if pn, err := types.ParseJID(c.GetPnJID()); j.Server == types.HiddenUserServer && err == nil && pn.Server == types.DefaultUserServer {
			_ = p.box.PutLIDMapping(p.ctx, j, pn)
		} else if lid, err := types.ParseJID(c.GetLidJID()); j.Server == types.DefaultUserServer && err == nil && lid.Server == types.HiddenUserServer {
			_ = p.box.PutLIDMapping(p.ctx, lid, j)
		}
		at := int64(max(c.GetConversationTimestamp(), c.GetLastMsgTimestamp()))
		if at == 0 && len(c.GetMessages()) == 0 {
			continue // a contact without a chat
		}
		text, mine, when := "", false, uint64(0)
		for _, m := range c.GetMessages() {
			w := m.GetMessage()
			if t, _ := body(w.GetMessage()); t != "" && w.GetMessageTimestamp() >= when {
				text, mine, when = t, w.GetKey().GetFromMe(), w.GetMessageTimestamp()
			}
		}
		k, fresh := p.home(j).String(), false
		p.change(j, func(x *chat) {
			if j.Server == types.GroupServer && c.GetName() != "" {
				x.Name = c.GetName()
			} else if x.Name == "" {
				x.Name = first(c.GetName(), c.GetDisplayName())
			}
			if at >= x.Time {
				fresh = true
				x.Time, x.Unread, x.Marked = at, int(c.GetUnreadCount()), c.GetMarkedAsUnread()
				x.Archived, x.Pinned, x.Expires = c.GetArchived(), c.GetPinned() > 0, c.GetEphemeralExpiration()
				x.ReadOnly = c.GetReadOnly() || c.GetSuspended() || c.GetTerminated()
			}
		})
		if text != "" {
			p.mu.Lock()
			if fresh || p.last[k] == "" {
				p.last[k] = line(text, mine)
			}
			p.mu.Unlock()
		}
	}
	p.tell()
}

func (p *program) group(g *types.GroupInfo) {
	if g.IsParent {
		return // a community itself is no chat
	}
	me, hidden := types.EmptyJID, types.EmptyJID
	if cli := p.client(); cli != nil {
		me, hidden = cli.Store.GetJID().ToNonAD(), cli.Store.GetLID().ToNonAD()
	}
	admin := false
	for _, x := range g.Participants {
		if a := x.JID.ToNonAD(); a == me || a == hidden || x.PhoneNumber.ToNonAD() == me {
			admin = x.IsAdmin || x.IsSuperAdmin
		}
	}
	p.change(g.JID, func(c *chat) {
		c.Name = g.Name
		c.ReadOnly = g.Suspended || (g.IsAnnounce && !admin)
		c.Expires = g.DisappearingTimer
		if c.Time == 0 {
			c.Time = g.GroupCreated.Unix()
		}
	})
}

// groups: names, and where you may write. Groups you have left go.
func (p *program) groups() {
	p.mu.Lock()
	due := time.Since(p.groupsAt) > 12*time.Hour
	p.mu.Unlock()
	if !due {
		return
	}
	if _, ok := p.up(); !ok {
		return
	}
	ctx, stop := context.WithTimeout(p.ctx, 30*time.Second)
	defer stop()
	all, err := p.client().GetJoinedGroups(ctx)
	if err != nil {
		return
	}
	in := map[string]bool{}
	for _, g := range all {
		in[g.JID.String()] = !g.IsParent
		p.group(g)
	}
	_ = p.box.do(func(s *state) {
		for k := range s.Chats {
			if strings.HasSuffix(k, "@"+types.GroupServer) && !in[k] {
				delete(s.Chats, k)
			}
		}
	})
	p.mu.Lock()
	p.groupsAt = time.Now()
	p.mu.Unlock()
	p.tell()
}

// ---- what the search needs

func (p *program) rows() []msg {
	me := types.EmptyJID
	rows := []msg{}
	p.mu.Lock()
	last := make(map[string]string, len(p.last))
	for k, v := range p.last {
		last[k] = v
	}
	p.mu.Unlock()
	p.box.mu.Lock()
	defer p.box.mu.Unlock()
	s := &p.box.st
	if s.Device == nil {
		return rows
	}
	me, _ = types.ParseJID(s.Device.ID)
	for k, c := range s.Chats {
		j, err := types.ParseJID(k)
		if err != nil {
			continue
		}
		group := j.Server == types.GroupServer
		name, phone, alias := c.Name, "", ""
		if !group {
			x := s.Contacts[k]
			if j.Server == types.DefaultUserServer {
				phone = j.User
				if lid := s.LIDs[j.User]; lid != "" {
					alias = lid + "@" + types.HiddenUserServer
				}
			}
			y := s.Contacts[alias]
			number := first(x.RedactedPhone, y.RedactedPhone)
			if phone != "" {
				number = "+" + phone
			}
			name = first(x.FullName, y.FullName, c.Name, x.BusinessName, y.BusinessName, x.PushName, y.PushName, number)
			if j.User == me.User && phone != "" {
				name = "Message yourself"
			}
		}
		name = strings.Join(strings.Fields(name), " ")
		if name == "" {
			continue
		}
		unread := c.Unread
		if unread == 0 && c.Marked {
			unread = 1
		}
		rows = append(rows, msg{"id": k, "hash": "", "name": name, "last": last[k], "at": c.Time, "unread": unread, "pinned": c.Pinned, "archived": c.Archived,
			"group": group, "readonly": c.ReadOnly, "user": "", "phone": phone, "photo": "p", "alias": alias})
	}
	return rows
}

func (p *program) teller() {
	for range p.news {
		time.Sleep(400 * time.Millisecond)
		select {
		case <-p.news:
		default:
		}
		if p.loggedIn() {
			say(msg{"is": "chats", "rows": p.rows()})
		}
	}
}

func (p *program) send(n any, to, text string) {
	answer := func(ok bool, why string, unsent bool) {
		say(msg{"is": "sent", "n": n, "ok": ok, "why": why, "unsent": unsent})
	}
	j, err := types.ParseJID(to)
	if err != nil || !isChat(j) || strings.TrimSpace(text) == "" {
		answer(false, "This chat can\u2019t be written to", false)
		return
	}
	known, expires, closed := false, uint32(0), false
	p.box.look(func(s *state) {
		if c := s.Chats[j.String()]; c != nil {
			known, expires, closed = true, c.Expires, c.ReadOnly
		}
	})
	if !known || closed { // only chats you already have: writing to strangers is what gets accounts banned
		answer(false, "You can\u2019t write in this chat", false)
		return
	}
	now := time.Now()
	p.mu.Lock()
	for len(p.sentAt) > 0 && now.Sub(p.sentAt[0]) > time.Minute {
		p.sentAt = p.sentAt[1:]
	}
	fast := len(p.sentAt) >= perMinute
	if !fast {
		p.sentAt = append(p.sentAt, now)
	}
	p.mu.Unlock()
	if fast {
		answer(false, "That\u2019s a lot of messages at once. Wait a minute, to keep your account safe", false)
		return
	}
	if why, ok := p.up(); !ok {
		answer(false, why, true)
		return
	}
	m := &waE2E.Message{Conversation: proto.String(text)}
	if expires > 0 { // the chat's messages disappear, so this one has to as well
		m = &waE2E.Message{ExtendedTextMessage: &waE2E.ExtendedTextMessage{Text: proto.String(text), ContextInfo: &waE2E.ContextInfo{Expiration: proto.Uint32(expires)}}}
	}
	ctx, stop := context.WithTimeout(p.ctx, 40*time.Second)
	defer stop()
	r, err := p.client().SendMessage(ctx, j, m, whatsmeow.SendRequestExtra{Timeout: 25 * time.Second, CheckPermissions: true})
	switch {
	case err == nil:
		at := r.Timestamp.Unix()
		p.change(j, func(c *chat) { c.Time, c.Unread, c.Marked = max(c.Time, at), 0, false })
		p.mu.Lock()
		p.last[p.home(j).String()] = line(text, true)
		p.mu.Unlock()
		answer(true, "", false)
	case errors.Is(err, whatsmeow.ErrNotConnected), errors.Is(err, whatsmeow.ErrNotLoggedIn):
		answer(false, "No connection to WhatsApp", true)
	case errors.Is(err, whatsmeow.ErrServerReturnedError), errors.Is(err, whatsmeow.ErrNoPermissionInGroup), errors.Is(err, whatsmeow.ErrNotInGroup), errors.Is(err, whatsmeow.ErrRecipientNotOnWhatsApp):
		answer(false, plain(err), false)
	default: // it may be on its way
		answer(false, "WhatsApp didn\u2019t answer. Look in the chat before you send it again", false)
	}
}

// pictures: small ones of the chats on the screen, one after the other, kept for a week.
func (p *program) pictures(all []any) {
	p.faceLock.Lock()
	defer p.faceLock.Unlock()
	_ = os.MkdirAll(p.faces, 0o700)
	for _, x := range all {
		f, _ := x.(msg)
		id, _ := f["id"].(string)
		to, _ := f["chat"].(string)
		j, err := types.ParseJID(to)
		if err != nil || !isChat(j) {
			continue
		}
		var pic string
		var at int64
		p.box.look(func(s *state) {
			if c := s.Chats[j.String()]; c != nil {
				pic, at = c.Picture, c.PictureAt
			}
		})
		file := func(n string) string { return filepath.Join(p.faces, "wa-"+regexp.MustCompile(`\W`).ReplaceAllString(n, "")+".jpg") }
		have := pic != "" && exists(file(pic))
		if time.Since(time.Unix(at, 0)) < pictureOK && (have || pic == "") {
			say(msg{"is": "face", "id": id, "path": map[bool]string{true: file(pic)}[have]})
			continue
		}
		if _, ok := p.up(); !ok {
			return
		}
		ctx, stop := context.WithTimeout(p.ctx, 15*time.Second)
		ask := &whatsmeow.GetProfilePictureParams{Preview: true}
		if have {
			ask.ExistingID = pic
		}
		info, err := p.client().GetProfilePictureInfo(ctx, j, ask)
		switch {
		case err == nil && info == nil && have: // still the same
		case err == nil && info != nil && info.URL != "" && fetch(ctx, info.URL, file(info.ID)) == nil:
			if have && pic != info.ID {
				_ = os.Remove(file(pic))
			}
			pic, have = info.ID, true
		case errors.Is(err, whatsmeow.ErrProfilePictureNotSet), errors.Is(err, whatsmeow.ErrProfilePictureUnauthorized):
			pic, have = "", false
		default:
			stop()
			say(msg{"is": "face", "id": id, "path": map[bool]string{true: file(pic)}[have]})
			continue
		}
		stop()
		_ = p.box.do(func(s *state) {
			if c := s.Chats[j.String()]; c != nil {
				c.Picture, c.PictureAt = pic, time.Now().Unix()
			}
		})
		say(msg{"is": "face", "id": id, "path": map[bool]string{true: file(pic)}[have]})
		time.Sleep(120 * time.Millisecond)
	}
}

func exists(f string) bool { _, err := os.Stat(f); return err == nil }

func fetch(ctx context.Context, url, file string) error {
	if !strings.HasPrefix(url, "https://") {
		return errors.New("not safe")
	}
	r, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return err
	}
	a, err := http.DefaultClient.Do(r)
	if err != nil {
		return err
	}
	defer a.Body.Close()
	b, err := io.ReadAll(io.LimitReader(a.Body, 1<<20))
	if err != nil || a.StatusCode != 200 || len(b) < 100 {
		return errors.New("no picture")
	}
	return writeFile(file, b)
}

// ---- the loop

func (p *program) do(m msg) {
	p.mu.Lock()
	p.busy++
	p.mu.Unlock()
	defer func() {
		_ = recover() // one bad answer doesn't end everything
		p.mu.Lock()
		p.busy--
		p.heard = time.Now()
		p.mu.Unlock()
	}()
	str := func(k string) string { s, _ := m[k].(string); return s }
	switch str("do") {
	case "login":
		p.login()
	case "chats":
		if !p.loggedIn() {
			say(msg{"is": "out", "left": false})
			return
		}
		say(msg{"is": "chats", "rows": p.rows()}) // what is known, at once; the news follow
		if why, ok := p.up(); !ok {
			if p.loggedIn() {
				say(msg{"is": "trouble", "what": "chats", "why": why})
			}
			return
		}
		p.groups()
	case "send":
		p.send(m["n"], str("chat"), str("text"))
	case "faces":
		all, _ := m["faces"].([]any)
		p.pictures(all)
	case "logout":
		p.logout()
	}
}

func (p *program) run(in io.Reader) {
	go p.teller()
	lines := make(chan msg, 32)
	go func() {
		defer close(lines)
		r := bufio.NewReaderSize(in, 1<<16)
		for {
			b, err := r.ReadBytes('\n')
			var m msg
			if json.Unmarshal(b, &m) == nil {
				lines <- m
			}
			if err != nil {
				return
			}
		}
	}()
	say(msg{"is": "ready"})
	tick := time.NewTicker(10 * time.Second)
	for {
		select {
		case m, ok := <-lines:
			if !ok || m["do"] == "quit" {
				p.end()
				return
			}
			p.mu.Lock()
			p.heard = time.Now()
			stop := p.stop
			p.mu.Unlock()
			if m["do"] == "stop" {
				if stop != nil {
					stop()
				}
				continue
			}
			go p.do(m)
		case <-tick.C:
			p.mu.Lock()
			idle := p.busy == 0 && time.Since(p.heard) > quiet
			p.mu.Unlock()
			if idle {
				p.end()
				return
			}
		}
	}
}

func (p *program) end() {
	for i := 0; i < 60; i++ { // a message on its way may still arrive
		p.mu.Lock()
		n := p.busy
		if p.stop != nil {
			p.stop()
		}
		p.mu.Unlock()
		if n == 0 {
			break
		}
		time.Sleep(50 * time.Millisecond)
	}
	p.down()
	_ = p.box.flush()
}

// only makes sure that there is one program per login: two with the same keys would disturb each other.
func only(file string) bool {
	name, err := windows.UTF16PtrFromString(file)
	if err != nil {
		return false
	}
	for i := 0; i < 60; i++ {
		h, err := windows.CreateFile(name, windows.GENERIC_WRITE, 0, nil, windows.OPEN_ALWAYS, windows.FILE_ATTRIBUTE_NORMAL|windows.FILE_FLAG_DELETE_ON_CLOSE, 0)
		if err == nil {
			_ = h // held until this program ends
			return true
		}
		time.Sleep(100 * time.Millisecond)
	}
	return false
}

func main() {
	if len(os.Args) < 3 {
		fmt.Fprintln(os.Stderr, "started by the plugin")
		os.Exit(2)
	}
	dir, version := os.Args[1], [3]uint32{1, 0, 0}
	_, _ = fmt.Sscanf(os.Args[2], "%d.%d.%d", &version[0], &version[1], &version[2])
	if !only(filepath.Join(dir, "whatsapp.lock")) {
		say(msg{"is": "trouble", "what": "start", "why": "It is still running from before"})
		os.Exit(1)
	}
	// Exactly what your phone shows under Linked devices. No false names.
	store.SetOSInfo("Fenn Notifications", version)
	p := newProgram(openBox(filepath.Join(dir, "whatsapp.keys")), filepath.Join(dir, "whatsapp-faces"))
	p.run(os.Stdin)
	os.Exit(0)
}
