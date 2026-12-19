package store

import (
	"bytes"
	"context"
	"errors"
	"io"
	"strings"
	"testing"
)

func TestLocalPutGetList(t *testing.T) {
	ctx := context.Background()
	l := Local{Root: t.TempDir()}
	for _, k := range []string{"sqlite/b.db.gz", "sqlite/a.db.gz", "other/x"} {
		if err := l.Put(ctx, k, bytes.NewReader([]byte(k)), "text/plain"); err != nil {
			t.Fatal(err)
		}
	}
	objs, err := l.List(ctx, "sqlite/")
	if err != nil || len(objs) != 2 || objs[0].Key != "sqlite/a.db.gz" {
		t.Fatalf("list: %v %v", objs, err)
	}
	rc, err := l.Get(ctx, "sqlite/a.db.gz")
	if err != nil {
		t.Fatal(err)
	}
	b, _ := io.ReadAll(rc)
	rc.Close()
	if string(b) != "sqlite/a.db.gz" {
		t.Fatalf("got %q", b)
	}
	if _, err := l.Get(ctx, "missing"); !errors.Is(err, ErrNotFound) {
		t.Fatalf("expected ErrNotFound, got %v", err)
	}
}

func TestLocalKeysCannotEscapeRoot(t *testing.T) {
	root := t.TempDir()
	l := Local{Root: root}
	if err := l.Put(context.Background(), "../../escape.txt", strings.NewReader("x"), ""); err != nil {
		t.Fatal(err)
	}
	if !strings.HasPrefix(l.URI("../../escape.txt"), root) {
		t.Fatalf("path escaped root: %s", l.URI("../../escape.txt"))
	}
}
