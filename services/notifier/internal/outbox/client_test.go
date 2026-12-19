package outbox

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestClaimAndReportSendTokenAndJSON(t *testing.T) {
	var reported Result
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Internal-Token") != "secret-token-123456" {
			http.Error(w, `{"title":"Invalid internal token"}`, http.StatusUnauthorized)
			return
		}
		switch r.URL.Path {
		case "/internal/notifications/claim":
			var body map[string]int
			_ = json.NewDecoder(r.Body).Decode(&body)
			if body["max"] != 5 {
				t.Errorf("max = %d", body["max"])
			}
			_, _ = w.Write([]byte(`[{"id":42,"channel":"email","recipient":"a@example.com","template":"received","payload":{"trackingCode":"PK-1"},"attempt":1}]`))
		case "/internal/notifications/42/result":
			_ = json.NewDecoder(r.Body).Decode(&reported)
			_, _ = w.Write([]byte(`{}`))
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	c := New(srv.URL+"/", "secret-token-123456")
	msgs, err := c.Claim(context.Background(), 5)
	if err != nil || len(msgs) != 1 || msgs[0].ID != 42 || !strings.Contains(string(msgs[0].Payload), "PK-1") {
		t.Fatalf("claim: %+v %v", msgs, err)
	}
	if err := c.Report(context.Background(), 42, Result{Success: true, ProviderMessageID: "ses-1"}); err != nil {
		t.Fatal(err)
	}
	if !reported.Success || reported.ProviderMessageID != "ses-1" {
		t.Fatalf("reported %+v", reported)
	}

	bad := New(srv.URL, "wrong")
	if _, err := bad.Claim(context.Background(), 5); err == nil || !strings.Contains(err.Error(), "401") {
		t.Fatalf("expected 401 error, got %v", err)
	}
}
