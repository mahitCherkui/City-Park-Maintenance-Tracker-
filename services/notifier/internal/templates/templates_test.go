package templates

import (
	"encoding/json"
	"strings"
	"testing"
	"time"
)

func renderer(t *testing.T) *Renderer {
	t.Helper()
	loc, _ := time.LoadLocation("America/Denver")
	r, err := NewRenderer("https://parks.example.org/", loc)
	if err != nil {
		t.Fatal(err)
	}
	return r
}

const payload = `{"trackingCode":"PK-ABC12345","category":"BrokenPlayEquipment","parkName":"Oak Hollow Playground",
	"status":"Submitted","slaDueAtUtc":"2026-06-01T18:00:00Z","reportCount":3,"resolution":"Replaced the swing chain"}`

func TestReceivedEmailHasCodeLinkAndLocalDeadline(t *testing.T) {
	m, err := renderer(t).Render("received", "email", json.RawMessage(payload))
	if err != nil {
		t.Fatal(err)
	}
	if m.Subject != "We received your report PK-ABC12345" {
		t.Errorf("subject %q", m.Subject)
	}
	for _, want := range []string{"broken play equipment at Oak Hollow Playground", "https://parks.example.org/?code=PK-ABC12345", "Mon Jun 1, 12:00 PM"} {
		if !strings.Contains(m.Body, want) {
			t.Errorf("body missing %q:\n%s", want, m.Body)
		}
	}
}

func TestEveryTemplateRendersBothChannelsAndSMSFitsOneSegment(t *testing.T) {
	r := renderer(t)
	for name := range specs {
		for _, ch := range []string{"email", "sms"} {
			m, err := r.Render(name, ch, json.RawMessage(payload))
			if err != nil {
				t.Fatalf("%s/%s: %v", name, ch, err)
			}
			if strings.Contains(m.Body, "<no value>") || strings.Contains(m.Subject, "<no value>") {
				t.Errorf("%s/%s has an unfilled field: %q", name, ch, m.Body)
			}
			if ch == "sms" && len(m.Body) > 160 {
				t.Errorf("%s sms is %d chars (>160): %q", name, len(m.Body), m.Body)
			}
		}
	}
}

func TestResolutionOnlyAppearsWhenPresent(t *testing.T) {
	r := renderer(t)
	with, _ := r.Render("resolved", "email", json.RawMessage(payload))
	if !strings.Contains(with.Body, "What we did: Replaced the swing chain") {
		t.Errorf("missing resolution:\n%s", with.Body)
	}
	without, _ := r.Render("resolved", "email", json.RawMessage(`{"trackingCode":"PK-1","category":"Litter"}`))
	if strings.Contains(without.Body, "What we did") || strings.Contains(without.Body, " at ") {
		t.Errorf("empty fields leaked into body:\n%s", without.Body)
	}
}

func TestRejectsBadInput(t *testing.T) {
	r := renderer(t)
	cases := []struct{ tmpl, ch, payload string }{
		{"nope", "email", payload},
		{"received", "fax", payload},
		{"received", "email", `{"category":"Litter"}`},
		{"received", "email", `not json`},
	}
	for _, c := range cases {
		if _, err := r.Render(c.tmpl, c.ch, json.RawMessage(c.payload)); err == nil {
			t.Errorf("expected error for %+v", c)
		}
	}
}
