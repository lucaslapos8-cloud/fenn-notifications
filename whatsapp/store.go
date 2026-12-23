package main

// Where the keys live: in memory, and in one file that Windows encrypts for the signed-in user (DPAPI).
// The library's own storage is a plain database; this one can't be read by another account or on another PC.
// Messages are never in it.

import (
	"bytes"
	"context"
	"encoding/gob"
	"errors"
	"os"
	"sort"
	"strings"
	"sync"
	"time"
	"unsafe"

	"go.mau.fi/whatsmeow/proto/waAdv"
	"go.mau.fi/whatsmeow/store"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/util/keys"
	"golang.org/x/sys/windows"
	"google.golang.org/protobuf/proto"
)

type savedDevice struct {
	ID, LID                                        string
	Noise, Identity, SignedKey                     [32]byte
	SignedID, Registration                         uint32
	SignedSig, Adv, Account                        []byte
	Platform, BusinessName, PushName, CompanionKey string
	LIDMigration                                   int64
}

type preKey struct {
	Priv     [32]byte
	Uploaded bool
}

type appVersion struct {
	Version uint64
	Hash    []byte
}

type mutation struct {
	Version uint64
	Value   []byte
}

type chatSetting struct {
	Muted            int64
	Pinned, Archived bool
	Root             string
}

type privacyToken struct {
	Token        []byte
	Time, Sender int64
}

// chat is what the search needs to know. No message texts: those stay in memory only.
type chat struct {
	Name             string
	Time             int64
	Unread           int
	Marked           bool // marked as unread by hand
	Pinned, Archived bool
	ReadOnly         bool
	Expires          uint32 // disappearing messages: after how many seconds
	Picture          string // the picture's number, "" when there is none
	PictureAt        int64  // when that was last asked
}

type state struct {
	Device     *savedDevice
	Identities map[string][32]byte
	Sessions   map[string][]byte
	PreKeys    map[uint32]preKey
	LastPreKey uint32
	SenderKeys map[string][]byte // group \n user
	SyncKeys   map[string]store.AppStateSyncKey
	Versions   map[string]appVersion
	Mutations  map[string]map[string]mutation
	Contacts   map[string]types.ContactInfo
	Settings   map[string]chatSetting
	Tokens     map[string]privacyToken
	Salt       []byte
	LIDs       map[string]string // phone number -> hidden number
	Hashes     map[[32]byte]int64
	Chats      map[string]*chat
	Until      int64 // restricted by WhatsApp until then: no tries before
}

func (s *state) fill() {
	mk := func(ok bool, f func()) {
		if ok {
			f()
		}
	}
	mk(s.Identities == nil, func() { s.Identities = map[string][32]byte{} })
	mk(s.Sessions == nil, func() { s.Sessions = map[string][]byte{} })
	mk(s.PreKeys == nil, func() { s.PreKeys = map[uint32]preKey{} })
	mk(s.SenderKeys == nil, func() { s.SenderKeys = map[string][]byte{} })
	mk(s.SyncKeys == nil, func() { s.SyncKeys = map[string]store.AppStateSyncKey{} })
	mk(s.Versions == nil, func() { s.Versions = map[string]appVersion{} })
	mk(s.Mutations == nil, func() { s.Mutations = map[string]map[string]mutation{} })
	mk(s.Contacts == nil, func() { s.Contacts = map[string]types.ContactInfo{} })
	mk(s.Settings == nil, func() { s.Settings = map[string]chatSetting{} })
	mk(s.Tokens == nil, func() { s.Tokens = map[string]privacyToken{} })
	mk(s.LIDs == nil, func() { s.LIDs = map[string]string{} })
	mk(s.Hashes == nil, func() { s.Hashes = map[[32]byte]int64{} })
	mk(s.Chats == nil, func() { s.Chats = map[string]*chat{} })
}

type sent struct {
	format string
	body   []byte
}

// box is the whole storage. Every change marks it; a moment later it is written.
type box struct {
	mu    sync.Mutex
	st    state
	back  map[string]string // hidden number -> phone number
	file  string
	dirty bool
	wake  chan struct{}
	wmu   sync.Mutex // one writer at a time
	out   map[string]sent
	moved map[string]bool
	fail  error
}

func crypt(data []byte, protect bool) ([]byte, error) {
	if len(data) == 0 {
		return nil, errors.New("empty")
	}
	in := windows.DataBlob{Size: uint32(len(data)), Data: &data[0]}
	var out windows.DataBlob
	var err error
	if protect {
		err = windows.CryptProtectData(&in, nil, nil, 0, nil, windows.CRYPTPROTECT_UI_FORBIDDEN, &out)
	} else {
		err = windows.CryptUnprotectData(&in, nil, nil, 0, nil, windows.CRYPTPROTECT_UI_FORBIDDEN, &out)
	}
	if err != nil {
		return nil, err
	}
	defer windows.LocalFree(windows.Handle(unsafe.Pointer(out.Data)))
	return bytes.Clone(unsafe.Slice(out.Data, out.Size)), nil
}

func openBox(file string) *box {
	b := &box{file: file, back: map[string]string{}, wake: make(chan struct{}, 1), out: map[string]sent{}, moved: map[string]bool{}}
	if raw, err := os.ReadFile(file); err == nil {
		if plain, err := crypt(raw, false); err == nil {
			var st state
			if gob.NewDecoder(bytes.NewReader(plain)).Decode(&st) == nil {
				b.st = st
			}
		}
	}
	b.st.fill()
	for pn, lid := range b.st.LIDs {
		b.back[lid] = pn
	}
	go func() {
		for range b.wake {
			time.Sleep(200 * time.Millisecond)
			b.flush()
		}
	}()
	return b
}

// changed: call with the lock held.
func (b *box) changed() {
	b.dirty = true
	select {
	case b.wake <- struct{}{}:
	default:
	}
}

// flush writes what changed, and replaces the old file only once the new one is complete.
func (b *box) flush() error {
	b.wmu.Lock()
	defer b.wmu.Unlock()
	b.mu.Lock()
	if !b.dirty {
		b.mu.Unlock()
		return b.fail
	}
	var buf bytes.Buffer
	err := gob.NewEncoder(&buf).Encode(&b.st)
	b.dirty = false
	b.mu.Unlock()
	if err == nil {
		var data []byte
		if data, err = crypt(buf.Bytes(), true); err == nil {
			err = writeFile(b.file, data)
		}
	}
	b.fail = err
	if err != nil {
		b.mu.Lock()
		b.dirty = true
		b.mu.Unlock()
	}
	return err
}

func writeFile(path string, data []byte) error {
	f, err := os.OpenFile(path+".tmp", os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o600)
	if err != nil {
		return err
	}
	if _, err = f.Write(data); err == nil {
		err = f.Sync()
	}
	if e := f.Close(); err == nil {
		err = e
	}
	if err != nil {
		return err
	}
	return os.Rename(path+".tmp", path)
}

func (b *box) do(f func(s *state)) error {
	b.mu.Lock()
	defer b.mu.Unlock()
	f(&b.st)
	b.changed()
	return nil
}

func (b *box) look(f func(s *state)) {
	b.mu.Lock()
	defer b.mu.Unlock()
	f(&b.st)
}

// ---- the device itself

func (b *box) device() *store.Device {
	d := &store.Device{Container: b, LIDs: b}
	b.mu.Lock()
	s := b.st.Device
	b.mu.Unlock()
	if s == nil {
		d.NoiseKey, d.IdentityKey = keys.NewKeyPair(), keys.NewKeyPair()
		d.RegistrationID, d.AdvSecretKey = randomNumber(), randomBytes(32)
		d.SignedPreKey = d.IdentityKey.CreateSignedPreKey(1)
		d.SetAllStores(b)
		return d
	}
	id, err := types.ParseJID(s.ID)
	if err != nil {
		return nil
	}
	d.ID = &id
	d.LID, _ = types.ParseJID(s.LID)
	d.NoiseKey, d.IdentityKey = keys.NewKeyPairFromPrivateKey(s.Noise), keys.NewKeyPairFromPrivateKey(s.Identity)
	d.SignedPreKey = &keys.PreKey{KeyPair: *keys.NewKeyPairFromPrivateKey(s.SignedKey), KeyID: s.SignedID}
	if len(s.SignedSig) == 64 {
		d.SignedPreKey.Signature = (*[64]byte)(bytes.Clone(s.SignedSig))
	}
	d.RegistrationID, d.AdvSecretKey = s.Registration, s.Adv
	d.Account = &waAdv.ADVSignedDeviceIdentity{}
	if proto.Unmarshal(s.Account, d.Account) != nil {
		return nil
	}
	d.Platform, d.BusinessName, d.PushName, d.CompanionMetaNonce, d.LIDMigrationTimestamp = s.Platform, s.BusinessName, s.PushName, s.CompanionKey, s.LIDMigration
	d.SetAllStores(b)
	d.Initialized = true
	return d
}

func (b *box) PutDevice(_ context.Context, d *store.Device) error {
	if d.ID == nil {
		return errors.New("no number yet")
	}
	acc, err := proto.Marshal(d.Account)
	if err != nil {
		return err
	}
	s := &savedDevice{ID: d.ID.String(), LID: d.LID.String(), Noise: *d.NoiseKey.Priv, Identity: *d.IdentityKey.Priv, SignedKey: *d.SignedPreKey.Priv, SignedID: d.SignedPreKey.KeyID,
		SignedSig: bytes.Clone(d.SignedPreKey.Signature[:]), Registration: d.RegistrationID, Adv: d.AdvSecretKey, Account: acc, Platform: d.Platform, BusinessName: d.BusinessName, PushName: d.PushName,
		CompanionKey: d.CompanionMetaNonce, LIDMigration: d.LIDMigrationTimestamp}
	_ = b.do(func(st *state) { st.Device = s })
	d.SetAllStores(b)
	d.LIDs, d.Container, d.Initialized = b, b, true
	return b.flush()
}

// DeleteDevice: logged out. Everything goes, the chat list too.
func (b *box) DeleteDevice(context.Context, *store.Device) error {
	b.wmu.Lock()
	defer b.wmu.Unlock()
	b.mu.Lock()
	defer b.mu.Unlock()
	b.st = state{}
	b.st.fill()
	b.back, b.dirty = map[string]string{}, false
	_ = os.Remove(b.file + ".tmp")
	if err := os.Remove(b.file); err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	return nil
}

// ---- identities and sessions

func (b *box) PutIdentity(_ context.Context, a string, key [32]byte) error {
	return b.do(func(s *state) { s.Identities[a] = key })
}

func (b *box) DeleteAllIdentities(_ context.Context, phone string) error {
	return b.do(func(s *state) { dropPrefix(s.Identities, phone+":") })
}

func (b *box) DeleteIdentity(_ context.Context, a string) error {
	return b.do(func(s *state) { delete(s.Identities, a) })
}

func (b *box) IsTrustedIdentity(_ context.Context, a string, key [32]byte) (ok bool, _ error) {
	b.look(func(s *state) { old, known := s.Identities[a]; ok = !known || old == key })
	return
}

func (b *box) GetSession(_ context.Context, a string) (r []byte, _ error) {
	b.look(func(s *state) { r = s.Sessions[a] })
	return
}

func (b *box) HasSession(_ context.Context, a string) (ok bool, _ error) {
	b.look(func(s *state) { _, ok = s.Sessions[a] })
	return
}

func (b *box) GetManySessions(_ context.Context, all []string) (map[string][]byte, error) {
	r := make(map[string][]byte, len(all))
	b.look(func(s *state) {
		for _, a := range all {
			r[a] = s.Sessions[a]
		}
	})
	return r, nil
}

func (b *box) PutSession(_ context.Context, a string, v []byte) error {
	return b.do(func(s *state) { s.Sessions[a] = bytes.Clone(v) })
}

func (b *box) PutManySessions(_ context.Context, all map[string][]byte) error {
	return b.do(func(s *state) {
		for a, v := range all {
			s.Sessions[a] = bytes.Clone(v)
		}
	})
}

func (b *box) DeleteAllSessions(_ context.Context, phone string) error {
	return b.do(func(s *state) { dropPrefix(s.Sessions, phone+":") })
}

func (b *box) DeleteSession(_ context.Context, a string) error {
	return b.do(func(s *state) { delete(s.Sessions, a) })
}

func dropPrefix[V any](m map[string]V, p string) {
	for k := range m {
		if strings.HasPrefix(k, p) {
			delete(m, k)
		}
	}
}

func movePrefix[V any](m map[string]V, from, to string) {
	for k, v := range m {
		if strings.HasPrefix(k, from+":") {
			m[to+k[len(from):]] = v
			delete(m, k)
		}
	}
}

func (b *box) MigratePNToLID(_ context.Context, pn, lid types.JID) error {
	from, to := pn.SignalAddressUser(), lid.SignalAddressUser()
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.moved[from] {
		return nil
	}
	b.moved[from] = true
	movePrefix(b.st.Sessions, from, to)
	movePrefix(b.st.Identities, from, to)
	for k, v := range b.st.SenderKeys {
		if g, u, _ := strings.Cut(k, "\n"); strings.HasPrefix(u, from+":") {
			b.st.SenderKeys[g+"\n"+to+u[len(from):]] = v
			delete(b.st.SenderKeys, k)
		}
	}
	b.changed()
	return nil
}

// ---- pre keys

func (s *state) newPreKey(uploaded bool) *keys.PreKey {
	s.LastPreKey++
	k := keys.NewPreKey(s.LastPreKey)
	s.PreKeys[k.KeyID] = preKey{*k.Priv, uploaded}
	return k
}

func (k preKey) open(id uint32) *keys.PreKey {
	return &keys.PreKey{KeyPair: *keys.NewKeyPairFromPrivateKey(k.Priv), KeyID: id}
}

func (b *box) GetOrGenPreKeys(_ context.Context, n uint32) (r []*keys.PreKey, _ error) {
	err := b.do(func(s *state) {
		var ids []uint32
		for id, k := range s.PreKeys {
			if !k.Uploaded {
				ids = append(ids, id)
			}
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		for _, id := range ids {
			if uint32(len(r)) < n {
				r = append(r, s.PreKeys[id].open(id))
			}
		}
		for uint32(len(r)) < n {
			r = append(r, s.newPreKey(false))
		}
	})
	if err == nil {
		err = b.flush() // WhatsApp must never hold a key that we could still lose
	}
	return r, err
}

func (b *box) GenOnePreKey(context.Context) (k *keys.PreKey, _ error) {
	_ = b.do(func(s *state) { k = s.newPreKey(true) })
	return k, b.flush()
}

func (b *box) GetPreKey(_ context.Context, id uint32) (r *keys.PreKey, _ error) {
	b.look(func(s *state) {
		if k, ok := s.PreKeys[id]; ok {
			r = k.open(id)
		}
	})
	return
}

func (b *box) RemovePreKey(_ context.Context, id uint32) error {
	return b.do(func(s *state) { delete(s.PreKeys, id) })
}

func (b *box) MarkPreKeysAsUploaded(_ context.Context, upTo uint32) error {
	return b.do(func(s *state) {
		for id, k := range s.PreKeys {
			if id <= upTo {
				k.Uploaded = true
				s.PreKeys[id] = k
			}
		}
	})
}

func (b *box) UploadedPreKeyCount(context.Context) (n int, _ error) {
	b.look(func(s *state) {
		for _, k := range s.PreKeys {
			if k.Uploaded {
				n++
			}
		}
	})
	return
}

func (b *box) PutSenderKey(_ context.Context, group, user string, v []byte) error {
	return b.do(func(s *state) { s.SenderKeys[group+"\n"+user] = bytes.Clone(v) })
}

func (b *box) GetSenderKey(_ context.Context, group, user string) (r []byte, _ error) {
	b.look(func(s *state) { r = s.SenderKeys[group+"\n"+user] })
	return
}

// ---- app state: contact names, pinned, archived

func (b *box) PutAppStateSyncKey(_ context.Context, id []byte, key store.AppStateSyncKey) error {
	return b.do(func(s *state) {
		if old, ok := s.SyncKeys[string(id)]; !ok || key.Timestamp > old.Timestamp {
			s.SyncKeys[string(id)] = key
		}
	})
}

func (b *box) GetAppStateSyncKey(_ context.Context, id []byte) (r *store.AppStateSyncKey, _ error) {
	b.look(func(s *state) {
		if k, ok := s.SyncKeys[string(id)]; ok {
			r = &k
		}
	})
	return
}

func (b *box) GetLatestAppStateSyncKeyID(context.Context) (r []byte, _ error) {
	b.look(func(s *state) {
		at := int64(-1 << 62)
		for id, k := range s.SyncKeys {
			if k.Timestamp > at {
				at, r = k.Timestamp, []byte(id)
			}
		}
	})
	return
}

func (b *box) GetAllAppStateSyncKeys(context.Context) (r []*store.AppStateSyncKey, _ error) {
	b.look(func(s *state) {
		for _, k := range s.SyncKeys {
			r = append(r, &k)
		}
	})
	sort.Slice(r, func(i, j int) bool { return r[i].Timestamp > r[j].Timestamp })
	return
}

func (b *box) PutAppStateVersion(_ context.Context, name string, v uint64, hash [128]byte) error {
	return b.do(func(s *state) { s.Versions[name] = appVersion{v, bytes.Clone(hash[:])} })
}

func (b *box) GetAppStateVersion(_ context.Context, name string) (v uint64, hash [128]byte, _ error) {
	b.look(func(s *state) {
		if x, ok := s.Versions[name]; ok && len(x.Hash) == 128 {
			v, hash = x.Version, [128]byte(x.Hash)
		}
	})
	return
}

// DeleteAppStateVersion: it starts again from nothing, so the old entries go as well (the library's own storage does the same).
func (b *box) DeleteAppStateVersion(_ context.Context, name string) error {
	return b.do(func(s *state) { delete(s.Versions, name); delete(s.Mutations, name) })
}

func (b *box) PutAppStateMutationMACs(_ context.Context, name string, v uint64, all []store.AppStateMutationMAC) error {
	return b.do(func(s *state) {
		m := s.Mutations[name]
		if m == nil {
			m = map[string]mutation{}
			s.Mutations[name] = m
		}
		for _, x := range all {
			if old, ok := m[string(x.IndexMAC)]; !ok || v >= old.Version {
				m[string(x.IndexMAC)] = mutation{v, bytes.Clone(x.ValueMAC)}
			}
		}
	})
}

func (b *box) DeleteAppStateMutationMACs(_ context.Context, name string, all [][]byte) error {
	return b.do(func(s *state) {
		for _, i := range all {
			delete(s.Mutations[name], string(i))
		}
	})
}

func (b *box) GetAppStateMutationMAC(_ context.Context, name string, i []byte) (r []byte, _ error) {
	b.look(func(s *state) { r = s.Mutations[name][string(i)].Value })
	return
}

// ---- contacts

func (b *box) contact(u types.JID, f func(c *types.ContactInfo)) {
	_ = b.do(func(s *state) {
		c := s.Contacts[u.String()]
		c.Found = true
		f(&c)
		s.Contacts[u.String()] = c
	})
}

func (b *box) PutPushName(_ context.Context, u types.JID, name string) (changed bool, old string, _ error) {
	b.contact(u, func(c *types.ContactInfo) { changed, old = c.PushName != name, c.PushName; c.PushName = name })
	if !changed {
		old = ""
	}
	return
}

func (b *box) PutBusinessName(_ context.Context, u types.JID, name string) (changed bool, old string, _ error) {
	b.contact(u, func(c *types.ContactInfo) { changed, old = c.BusinessName != name, c.BusinessName; c.BusinessName = name })
	if !changed {
		old = ""
	}
	return
}

// PutContactName: the interface names the two the other way round, but the library passes the first name first.
func (b *box) PutContactName(_ context.Context, u types.JID, first, full string) error {
	b.contact(u, func(c *types.ContactInfo) { c.FirstName, c.FullName = first, full })
	return nil
}

func (b *box) PutAllContactNames(_ context.Context, all []store.ContactEntry) error {
	for _, e := range all {
		b.contact(e.JID, func(c *types.ContactInfo) { c.FirstName, c.FullName = e.FirstName, e.FullName })
	}
	return nil
}

func (b *box) PutManyRedactedPhones(_ context.Context, all []store.RedactedPhoneEntry) error {
	for _, e := range all {
		b.contact(e.JID, func(c *types.ContactInfo) { c.RedactedPhone = e.RedactedPhone })
	}
	return nil
}

func (b *box) GetContact(_ context.Context, u types.JID) (c types.ContactInfo, _ error) {
	b.look(func(s *state) { c = s.Contacts[u.String()] })
	return
}

func (b *box) GetAllContacts(context.Context) (map[types.JID]types.ContactInfo, error) {
	r := map[types.JID]types.ContactInfo{}
	b.look(func(s *state) {
		for k, c := range s.Contacts {
			if j, err := types.ParseJID(k); err == nil {
				r[j] = c
			}
		}
	})
	return r, nil
}

// ---- chat settings

func (b *box) setting(c types.JID, f func(x *chatSetting)) error {
	return b.do(func(s *state) { x := s.Settings[c.String()]; f(&x); s.Settings[c.String()] = x })
}

func (b *box) PutMutedUntil(_ context.Context, c types.JID, t time.Time) error {
	v := int64(0)
	if t == store.MutedForever {
		v = -1
	} else if !t.IsZero() {
		v = t.Unix()
	}
	return b.setting(c, func(x *chatSetting) { x.Muted = v })
}

func (b *box) PutPinned(_ context.Context, c types.JID, on bool) error {
	return b.setting(c, func(x *chatSetting) { x.Pinned = on })
}

func (b *box) PutArchived(_ context.Context, c types.JID, on bool) error {
	return b.setting(c, func(x *chatSetting) { x.Archived = on })
}

func (b *box) PutWASARootSecretID(_ context.Context, c types.JID, id types.MessageID) error {
	return b.setting(c, func(x *chatSetting) { x.Root = id })
}

func (b *box) GetWASARootSecretID(_ context.Context, c types.JID) (id types.MessageID, _ error) {
	b.look(func(s *state) { id = s.Settings[c.String()].Root })
	return
}

func (b *box) GetChatSettings(_ context.Context, c types.JID) (r types.LocalChatSettings, _ error) {
	b.look(func(s *state) {
		x, ok := s.Settings[c.String()]
		r.Found, r.Pinned, r.Archived = ok, x.Pinned, x.Archived
		if x.Muted < 0 {
			r.MutedUntil = store.MutedForever
		} else if x.Muted > 0 {
			r.MutedUntil = time.Unix(x.Muted, 0)
		}
	})
	return
}

// ---- secrets of single messages (for edits, votes and reactions): not needed here, so not kept

func (b *box) PutMessageSecrets(context.Context, []store.MessageSecretInsert) error { return nil }

func (b *box) PutMessageSecret(context.Context, types.JID, types.JID, types.MessageID, []byte) error {
	return nil
}

func (b *box) GetMessageSecret(context.Context, types.JID, types.JID, types.MessageID) ([]byte, types.JID, error) {
	return nil, types.EmptyJID, nil
}

// ---- tokens WhatsApp hands out for each contact

func (b *box) PutPrivacyTokens(_ context.Context, all ...store.PrivacyToken) error {
	return b.do(func(s *state) {
		for _, t := range all {
			k := t.User.ToNonAD().String()
			old, ok := s.Tokens[k]
			if ok && t.Timestamp.Unix() < old.Time {
				continue
			}
			n := privacyToken{Token: bytes.Clone(t.Token), Time: t.Timestamp.Unix(), Sender: old.Sender}
			if !t.SenderTimestamp.IsZero() {
				n.Sender = t.SenderTimestamp.Unix()
			}
			s.Tokens[k] = n
		}
	})
}

func (b *box) GetPrivacyToken(_ context.Context, u types.JID) (r *store.PrivacyToken, _ error) {
	u = u.ToNonAD()
	b.look(func(s *state) {
		names := []string{u.String()}
		if u.Server == types.HiddenUserServer && b.back[u.User] != "" {
			names = append(names, types.NewJID(b.back[u.User], types.DefaultUserServer).String())
		} else if u.Server == types.DefaultUserServer && s.LIDs[u.User] != "" {
			names = append(names, types.NewJID(s.LIDs[u.User], types.HiddenUserServer).String())
		}
		at := int64(-1)
		for _, n := range names {
			if t, ok := s.Tokens[n]; ok && t.Time > at {
				at, r = t.Time, &store.PrivacyToken{User: u, Token: t.Token, Timestamp: time.Unix(t.Time, 0)}
				if t.Sender > 0 {
					r.SenderTimestamp = time.Unix(t.Sender, 0)
				}
			}
		}
	})
	return
}

func (b *box) DeleteExpiredPrivacyTokens(_ context.Context, cut time.Time) (n int64, _ error) {
	err := b.do(func(s *state) {
		for k, t := range s.Tokens {
			if t.Time < cut.Unix() {
				delete(s.Tokens, k)
				n++
			}
		}
	})
	return n, err
}

func (b *box) PutNCTSalt(_ context.Context, v []byte) error {
	return b.do(func(s *state) { s.Salt = bytes.Clone(v) })
}

func (b *box) GetNCTSalt(context.Context) (r []byte, _ error) {
	b.look(func(s *state) { r = s.Salt })
	return
}

func (b *box) DeleteNCTSalt(context.Context) error {
	return b.do(func(s *state) { s.Salt = nil })
}

// ---- what was decrypted already: only fingerprints, never the text

func (b *box) GetBufferedEvent(_ context.Context, h [32]byte) (r *store.BufferedEvent, _ error) {
	b.look(func(s *state) {
		if t, ok := s.Hashes[h]; ok {
			r = &store.BufferedEvent{InsertTime: time.UnixMilli(t), ServerTime: time.UnixMilli(t)}
		}
	})
	return
}

func (b *box) PutBufferedEvent(_ context.Context, h [32]byte, _ []byte, _ time.Time) error {
	return b.do(func(s *state) { s.Hashes[h] = time.Now().UnixMilli() })
}

func (b *box) DoDecryptionTxn(ctx context.Context, f func(context.Context) error) error { return f(ctx) }

func (b *box) ClearBufferedEventPlaintext(context.Context, [32]byte) error { return nil }

func (b *box) DeleteOldBufferedHashes(context.Context) error {
	return b.do(func(s *state) {
		old := time.Now().Add(-14 * 24 * time.Hour).UnixMilli()
		for h, t := range s.Hashes {
			if t < old {
				delete(s.Hashes, h)
			}
		}
	})
}

// What was just sent, in case the other side asks for it once more. In memory only.
func (b *box) GetOutgoingEvent(_ context.Context, c, alt types.JID, id types.MessageID) (string, []byte, error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	for _, j := range []types.JID{c, alt} {
		if x, ok := b.out[j.String()+"\n"+id]; ok {
			return x.format, x.body, nil
		}
	}
	return "", nil, errors.New("not known")
}

func (b *box) AddOutgoingEvent(_ context.Context, c types.JID, id types.MessageID, format string, body []byte) error {
	b.mu.Lock()
	defer b.mu.Unlock()
	b.out[c.String()+"\n"+id] = sent{format, bytes.Clone(body)}
	return nil
}

func (b *box) DeleteOldOutgoingEvents(context.Context) error { return nil }

// ---- phone numbers and WhatsApp's hidden numbers

func (b *box) link(pn, lid string) {
	if old := b.st.LIDs[pn]; old != "" && old != lid {
		delete(b.back, old)
	}
	if old := b.back[lid]; old != "" && old != pn {
		delete(b.st.LIDs, old)
	}
	b.st.LIDs[pn], b.back[lid] = lid, pn
}

func (b *box) PutLIDMapping(ctx context.Context, lid, pn types.JID) error {
	return b.PutManyLIDMappings(ctx, []store.LIDMapping{{LID: lid, PN: pn}})
}

func (b *box) PutManyLIDMappings(_ context.Context, all []store.LIDMapping) error {
	b.mu.Lock()
	defer b.mu.Unlock()
	for _, m := range all {
		if m.LID.Server == types.HiddenUserServer && m.PN.Server == types.DefaultUserServer && b.st.LIDs[m.PN.User] != m.LID.User {
			b.link(m.PN.User, m.LID.User)
			b.changed()
		}
	}
	return nil
}

func (b *box) GetPNForLID(_ context.Context, lid types.JID) (r types.JID, _ error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if pn := b.back[lid.User]; pn != "" && lid.Server == types.HiddenUserServer {
		r = types.JID{User: pn, Device: lid.Device, Server: types.DefaultUserServer}
	}
	return
}

func (b *box) GetLIDForPN(_ context.Context, pn types.JID) (r types.JID, _ error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if lid := b.st.LIDs[pn.User]; lid != "" && pn.Server == types.DefaultUserServer {
		r = types.JID{User: lid, Device: pn.Device, Server: types.HiddenUserServer}
	}
	return
}

func (b *box) GetManyLIDsForPNs(ctx context.Context, all []types.JID) (map[types.JID]types.JID, error) {
	r := map[types.JID]types.JID{}
	for _, pn := range all {
		if lid, _ := b.GetLIDForPN(ctx, pn); !lid.IsEmpty() {
			r[pn] = lid
		}
	}
	return r, nil
}

var _ store.AllStores = (*box)(nil)
var _ store.DeviceContainer = (*box)(nil)
