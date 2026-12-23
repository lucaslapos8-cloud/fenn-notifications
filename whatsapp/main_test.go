package main

import (
	"bytes"
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"go.mau.fi/libsignal/keys/prekey"
	"go.mau.fi/libsignal/protocol"
	"go.mau.fi/libsignal/serialize"
	"go.mau.fi/libsignal/session"
	"go.mau.fi/libsignal/util/optional"
	"go.mau.fi/libsignal/ecc"
	"go.mau.fi/libsignal/keys/identity"
	"go.mau.fi/whatsmeow/proto/waAdv"
	"go.mau.fi/whatsmeow/proto/waCommon"
	"go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/proto/waHistorySync"
	"go.mau.fi/whatsmeow/proto/waSyncAction"
	"go.mau.fi/whatsmeow/proto/waWeb"
	"go.mau.fi/whatsmeow/store"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
	"google.golang.org/protobuf/proto"
)

var ctx = context.Background()

func must(t *testing.T, ok bool, what string) {
	t.Helper()
	if !ok {
		t.Error("BAD:", what)
	}
}

func person(t *testing.T, dir, number, hidden string) (*box, *store.Device) {
	b := openBox(filepath.Join(dir, number))
	d := b.device()
	id, lid := types.NewADJID(number, 0, 3), types.JID{User: hidden, Device: 3, Server: types.HiddenUserServer}
	d.ID, d.LID, d.PushName, d.Account = &id, lid, "Me "+number, &waAdv.ADVSignedDeviceIdentity{Details: []byte("x")}
	if err := d.Save(ctx); err != nil {
		t.Fatal(err)
	}
	return b, d
}

func again(t *testing.T, b *box) (*box, *store.Device) {
	if err := b.flush(); err != nil {
		t.Fatal(err)
	}
	n := openBox(b.file)
	d := n.device()
	if d == nil || d.ID == nil {
		t.Fatal("not read again")
	}
	return n, d
}

// Two made-up accounts write to each other; between the messages everything is saved, thrown away and read again.
func TestConversation(t *testing.T) {
	dir := t.TempDir()
	ab, a := person(t, dir, "111", "9111")
	bb, b := person(t, dir, "222", "9222")
	pre, err := bb.GetOrGenPreKeys(ctx, 5)
	must(t, err == nil && len(pre) == 5, "pre keys")
	one := pre[2]
	bundle := prekey.NewBundle(b.RegistrationID, 3, optional.NewOptionalUint32(one.KeyID), b.SignedPreKey.KeyID, ecc.NewDjbECPublicKey(*one.Pub), ecc.NewDjbECPublicKey(*b.SignedPreKey.Pub), *b.SignedPreKey.Signature, identity.NewKey(ecc.NewDjbECPublicKey(*b.IdentityKey.Pub)))
	ser := serialize.NewProtoBufSerializer()
	toB, toA := protocol.NewSignalAddress("222", 3), protocol.NewSignalAddress("111", 3)
	if err := session.NewBuilderFromSignal(a, toB, ser).ProcessBundle(ctx, bundle); err != nil {
		t.Fatal(err)
	}
	for i, text := range []string{"ahoj", "čau 👋", "third", "4", "5"} {
		c := session.NewCipher(session.NewBuilderFromSignal(a, toB, ser), toB)
		m, err := c.Encrypt(ctx, []byte(text))
		if err != nil {
			t.Fatal(i, err)
		}
		var got []byte
		r := session.NewCipher(session.NewBuilderFromSignal(b, toA, ser), toA)
		if m.Type() == protocol.PREKEY_TYPE {
			x, e := protocol.NewPreKeySignalMessageFromBytes(m.Serialize(), ser.PreKeySignalMessage, ser.SignalMessage)
			if e != nil {
				t.Fatal(e)
			}
			got, err = r.DecryptMessage(ctx, x)
		} else {
			x, e := protocol.NewSignalMessageFromBytes(m.Serialize(), ser.SignalMessage)
			if e != nil {
				t.Fatal(e)
			}
			got, err = r.Decrypt(ctx, x)
		}
		must(t, err == nil && string(got) == text, "message "+text)
		ab, a = again(t, ab)
		bb, b = again(t, bb)
		ab, a, bb, b, toA, toB = bb, b, ab, a, toB, toA // now the other one writes
	}
}

func TestStorage(t *testing.T) {
	dir := t.TempDir()
	b, d := person(t, dir, "111", "9111")
	pn, lid := types.NewJID("555", types.DefaultUserServer), types.NewJID("9555", types.HiddenUserServer)
	k := [32]byte{1, 2, 3}
	_ = b.PutIdentity(ctx, "555:0", k)
	_ = b.PutIdentity(ctx, "5551:0", k)
	_ = b.PutSession(ctx, "555:0", []byte("secret-session"))
	_ = b.PutSession(ctx, "5551:0", []byte("other"))
	_ = b.PutSenderKey(ctx, "g@g.us", "555:0", []byte("sk"))
	_ = b.PutLIDMapping(ctx, lid, pn)
	_ = b.PutAppStateVersion(ctx, "regular", 7, [128]byte{9})
	_ = b.PutAppStateMutationMACs(ctx, "regular", 7, []store.AppStateMutationMAC{{IndexMAC: []byte("i"), ValueMAC: []byte("v7")}})
	_ = b.PutAppStateMutationMACs(ctx, "regular", 6, []store.AppStateMutationMAC{{IndexMAC: []byte("i"), ValueMAC: []byte("v6")}})
	_ = b.PutPrivacyTokens(ctx, store.PrivacyToken{User: lid, Token: []byte("tok"), Timestamp: time.Unix(50, 0), SenderTimestamp: time.Unix(60, 0)})
	_ = b.PutPrivacyTokens(ctx, store.PrivacyToken{User: lid, Token: []byte("old"), Timestamp: time.Unix(40, 0)})
	_ = b.PutContactName(ctx, pn, "Anna", "Anna K")
	ch, old, _ := b.PutPushName(ctx, pn, "annie")
	must(t, ch && old == "", "push name")
	ch, _, _ = b.PutPushName(ctx, pn, "annie")
	must(t, !ch, "push name twice")
	keys1, _ := b.GetOrGenPreKeys(ctx, 3)
	_ = b.MarkPreKeysAsUploaded(ctx, keys1[2].KeyID)
	raw, _ := os.ReadFile(b.file)
	must(t, len(raw) > 0 && !bytes.Contains(raw, []byte("555")), "encrypted at once")
	b, d2 := again(t, b)
	raw, _ = os.ReadFile(b.file)
	for _, s := range []string{"secret-session", "Anna", "9555", "regular"} {
		must(t, !bytes.Contains(raw, []byte(s)), "readable in the file: "+s)
	}
	must(t, *d2.NoiseKey.Priv == *d.NoiseKey.Priv && *d2.SignedPreKey.Signature == *d.SignedPreKey.Signature && d2.RegistrationID == d.RegistrationID && d2.GetJID() == d.GetJID() && d2.GetLID() == d.GetLID() && d2.PushName == d.PushName, "device")
	must(t, *d2.IdentityKey.Pub == *d.IdentityKey.Pub, "public key")
	n, _ := b.UploadedPreKeyCount(ctx)
	more, _ := b.GetOrGenPreKeys(ctx, 2)
	must(t, n == 3 && more[0].KeyID == 4, "pre keys go on")
	_ = b.RemovePreKey(ctx, more[1].KeyID)
	next, _ := b.GenOnePreKey(ctx)
	must(t, next.KeyID == 6, "a used number never comes again")
	v, h, _ := b.GetAppStateVersion(ctx, "regular")
	m, _ := b.GetAppStateMutationMAC(ctx, "regular", []byte("i"))
	must(t, v == 7 && h[0] == 9 && string(m) == "v7", "app state")
	tok, _ := b.GetPrivacyToken(ctx, pn)
	must(t, tok != nil && string(tok.Token) == "tok" && tok.SenderTimestamp.Unix() == 60, "token by the other number")
	ok, _ := b.IsTrustedIdentity(ctx, "555:0", [32]byte{})
	yes, _ := b.IsTrustedIdentity(ctx, "777:0", [32]byte{})
	must(t, !ok && yes, "identities")
	_ = b.MigratePNToLID(ctx, pn, lid)
	s1, _ := b.GetSession(ctx, "555:0")
	s2, _ := b.GetSession(ctx, "9555_1:0")
	s3, _ := b.GetSession(ctx, "5551:0")
	sk, _ := b.GetSenderKey(ctx, "g@g.us", "9555_1:0")
	must(t, s1 == nil && string(s2) == "secret-session" && string(s3) == "other" && string(sk) == "sk", "moved to the hidden number, and only that one")
	none, _ := b.GetSession(ctx, "nobody:0")
	has, _ := b.HasSession(ctx, "nobody:0")
	must(t, none == nil && !has, "unknown session")
	_ = d2.Delete(ctx)
	must(t, !exists(b.file) && d2.ID == nil, "logged out: the file is gone")
	time.Sleep(350 * time.Millisecond)
	must(t, !exists(b.file), "and stays gone")
}

func hear(f func()) string {
	var buf bytes.Buffer
	sayLock.Lock()
	sayTo = &buf
	sayLock.Unlock()
	f()
	sayLock.Lock()
	defer sayLock.Unlock()
	sayTo = os.Stdout
	return buf.String()
}

func TestChats(t *testing.T) {
	b, _ := person(t, t.TempDir(), "111", "9111")
	p := newProgram(b, t.TempDir())
	anna, annaHidden, dad := types.NewJID("555", types.DefaultUserServer), types.NewJID("9555", types.HiddenUserServer), types.NewJID("666", types.DefaultUserServer)
	crew, news := types.NewJID("123-4", types.GroupServer), types.NewJID("777", types.GroupServer)
	hm := func(text string, mine bool, at uint64) *waHistorySync.HistorySyncMsg {
		return &waHistorySync.HistorySyncMsg{Message: &waWeb.WebMessageInfo{Key: &waCommon.MessageKey{FromMe: &mine}, Message: &waE2E.Message{Conversation: &text}, MessageTimestamp: &at}}
	}
	S, U := proto.String, proto.Uint64
	p.handle(&events.HistorySync{Data: &waHistorySync.HistorySync{Conversations: []*waHistorySync.Conversation{
		{ID: S(annaHidden.String()), PnJID: S(anna.String()), ConversationTimestamp: U(100), UnreadCount: proto.Uint32(2), Messages: []*waHistorySync.HistorySyncMsg{hm("newest", false, 100), hm("older", true, 90)}},
		{ID: S(crew.String()), Name: S("Crew"), ConversationTimestamp: U(90), Pinned: proto.Uint32(5), EphemeralExpiration: proto.Uint32(86400)},
		{ID: S(dad.String()), ConversationTimestamp: U(80), Archived: proto.Bool(true)}, {ID: S(news.String()), Name: S("News"), ConversationTimestamp: U(70)},
		{ID: S("888@s.whatsapp.net")}, {ID: S("status@broadcast"), ConversationTimestamp: U(99)}}}})
	_ = b.PutContactName(ctx, annaHidden, "Anna", "Anna Kováčová")
	_, _, _ = b.PutPushName(ctx, dad, "Peter")
	row := func(j types.JID) msg {
		for _, r := range p.rows() {
			if r["id"] == j.String() {
				return r
			}
		}
		return nil
	}
	a := row(anna)
	must(t, len(p.rows()) == 4, "four chats, no contacts without one, no status")
	must(t, a != nil && a["name"] == "Anna Kováčová" && a["last"] == "newest" && a["unread"] == 2 && a["phone"] == "555" && a["alias"] == annaHidden.String(), "a person known by both numbers is there once")
	must(t, row(dad)["name"] == "Peter" && row(dad)["archived"] == true && row(crew)["pinned"] == true && row(crew)["group"] == true, "names and marks")
	say1 := func(id string, chat types.JID, mine bool, at int64, m *waE2E.Message) {
		p.handle(&events.Message{Info: types.MessageInfo{MessageSource: types.MessageSource{Chat: chat, Sender: chat, IsFromMe: mine, IsGroup: chat.Server == types.GroupServer}, ID: id, Timestamp: time.Unix(at, 0)}, Message: m})
	}
	say1("1", annaHidden, false, 200, &waE2E.Message{ImageMessage: &waE2E.ImageMessage{}})
	say1("1", annaHidden, false, 200, &waE2E.Message{ImageMessage: &waE2E.ImageMessage{}})
	say1("2", anna, false, 210, &waE2E.Message{ReactionMessage: &waE2E.ReactionMessage{Text: S("x")}})
	a = row(anna)
	must(t, a["unread"] == 3 && a["last"] == "Photo" && a["at"] == int64(200), "one new message counts once, a reaction not at all")
	p.handle(&events.Receipt{MessageSource: types.MessageSource{Chat: annaHidden}, Type: types.ReceiptTypeRead})
	must(t, row(anna)["unread"] == 3, "the other one reading changes nothing")
	p.handle(&events.Receipt{MessageSource: types.MessageSource{Chat: annaHidden}, Type: types.ReceiptTypeReadSelf})
	must(t, row(anna)["unread"] == 0, "read on the phone")
	p.handle(&events.MarkChatAsRead{JID: anna, Action: &waSyncAction.MarkChatAsReadAction{Read: proto.Bool(false)}})
	must(t, row(anna)["unread"] == 1, "marked as unread")
	say1("3", dad, true, 300, &waE2E.Message{ExtendedTextMessage: &waE2E.ExtendedTextMessage{Text: S("two\nlines"), ContextInfo: &waE2E.ContextInfo{Expiration: proto.Uint32(77)}}})
	must(t, row(dad)["last"] == "You: two lines" && b.st.Chats[dad.String()].Expires == 77, "mine, and it disappears")
	p.group(&types.GroupInfo{JID: news, GroupName: types.GroupName{Name: "News 2"}, GroupAnnounce: types.GroupAnnounce{IsAnnounce: true}})
	must(t, row(news)["name"] == "News 2" && row(news)["readonly"] == true, "only admins write there")
	p.handle(&events.DeleteChat{JID: crew})
	must(t, row(crew) == nil, "deleted")

	// Sending: everything that has to be refused before WhatsApp hears of it.
	try := func(to, text string) string { return hear(func() { p.send(1, to, text) }) }
	_ = b.do(func(s *state) { s.Until = time.Now().Add(3 * time.Hour).Unix() })
	must(t, strings.Contains(try("888@s.whatsapp.net", "x"), "can\u2019t write"), "a stranger")
	must(t, strings.Contains(try(news.String(), "x"), "can\u2019t write"), "a closed group")
	must(t, strings.Contains(try("status@broadcast", "x"), "can\u2019t be written"), "a status")
	r := try(anna.String(), "x")
	must(t, strings.Contains(r, "restricted your account for 3 hours") && strings.Contains(r, `"unsent":true`), "restricted: "+r)
	for i := 0; i < perMinute; i++ {
		r = try(anna.String(), "x")
	}
	must(t, strings.Contains(r, "a lot of messages"), "too fast")
	must(t, p.client() == nil, "never connected")
	_ = b.do(func(s *state) { s.Until = 0 })
	out := hear(func() { p.handle(&events.TemporaryBan{Expire: 30 * time.Hour}) })
	must(t, strings.Contains(out, "30 hours") && b.st.Until > time.Now().Add(29*time.Hour).Unix(), "a ban is remembered: "+out)
	out = hear(func() { p.handle(&events.LoggedOut{Reason: events.ConnectFailureLoggedOut}) })
	must(t, strings.Contains(out, `"is":"out"`) && !p.loggedIn() && len(p.rows()) == 0 && !exists(b.file), "ended on the phone: everything gone")
	raw := strings.Join([]string{"newest", "two lines"}, "")
	_ = raw
}

// No text of a message ever reaches the disk.
func TestNothingSaved(t *testing.T) {
	b, _ := person(t, t.TempDir(), "111", "9111")
	p := newProgram(b, t.TempDir())
	p.handle(&events.Message{Info: types.MessageInfo{MessageSource: types.MessageSource{Chat: types.NewJID("5", types.DefaultUserServer)}, ID: "1", Timestamp: time.Now()}, Message: &waE2E.Message{Conversation: proto.String("PRIVATE WORDS")}})
	_ = b.flush()
	raw, _ := os.ReadFile(b.file)
	clear, err := crypt(raw, false)
	must(t, err == nil && len(clear) > 0 && !bytes.Contains(clear, []byte("PRIVATE")), "a message on the disk")
	must(t, p.rows()[0]["last"] == "PRIVATE WORDS", "but in the search")
}
