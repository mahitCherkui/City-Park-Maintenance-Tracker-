// Package templates renders resident-facing messages. Templates are compiled into the binary;
// SMS bodies are kept under one 160-character GSM segment where possible.
package templates

import (
	"bytes"
	"encoding/json"
	"fmt"
	"strings"
	"text/template"
	"time"
)

// Payload is the data the API puts in each outbox row.
type Payload struct {
	TrackingCode string     `json:"trackingCode"`
	Category     string     `json:"category"`
	ParkName     *string    `json:"parkName"`
	Status       string     `json:"status"`
	SLADueAtUTC  *time.Time `json:"slaDueAtUtc"`
	ReportCount  int        `json:"reportCount"`
	Resolution   *string    `json:"resolution"`
}

// Rendered is a ready-to-send message.
type Rendered struct {
	Subject string // email only
	Body    string
}

type spec struct{ subject, email, sms string }

var specs = map[string]spec{
	"received": {
		subject: "We received your report {{.TrackingCode}}",
		email: `Thanks for reporting {{.What}}{{.Where}}.

Your tracking code is {{.TrackingCode}}. {{if .Due}}We aim to respond by {{.Due}}.{{end}}
Check progress any time: {{.Link}}

City Parks Maintenance`,
		sms: `Parks: got your report {{.TrackingCode}} ({{.What}}). Track it: {{.Link}}`,
	},
	"received_merged": {
		subject: "Your report joined {{.TrackingCode}}",
		email: `Thanks for reporting {{.What}}{{.Where}}. Others have reported the same problem, so your
report was added to {{.TrackingCode}} ({{.ReportCount}} reports so far). We'll update you as work progresses.

{{.Link}}

City Parks Maintenance`,
		sms: `Parks: thanks! Your report was added to {{.TrackingCode}} ({{.ReportCount}} reports). {{.Link}}`,
	},
	"assigned": {
		subject: "A crew has been assigned to {{.TrackingCode}}",
		email:   "A maintenance crew has been assigned to {{.What}}{{.Where}} ({{.TrackingCode}}).\n\n{{.Link}}\n\nCity Parks Maintenance",
		sms:     `Parks: a crew is assigned to {{.TrackingCode}}. {{.Link}}`,
	},
	"in_progress": {
		subject: "Work has started on {{.TrackingCode}}",
		email:   "Our crew has started work on {{.What}}{{.Where}} ({{.TrackingCode}}).\n\n{{.Link}}\n\nCity Parks Maintenance",
		sms:     `Parks: work started on {{.TrackingCode}}.`,
	},
	"resolved": {
		subject: "Fixed: {{.TrackingCode}}",
		email: `Good news: {{.What}}{{.Where}} has been fixed.{{if .Resolution}}

What we did: {{.Resolution}}{{end}}

If the problem comes back, reply to this email or file a new report: {{.Link}}

City Parks Maintenance`,
		sms: `Parks: {{.TrackingCode}} is fixed. Thanks for helping keep our parks safe!`,
	},
	"rejected": {
		subject: "Update on {{.TrackingCode}}",
		email:   "We reviewed {{.What}}{{.Where}} ({{.TrackingCode}}) and won't be scheduling work for it. If you think this is a mistake, please file a new report with more detail.\n\n{{.Link}}\n\nCity Parks Maintenance",
		sms:     `Parks: we reviewed {{.TrackingCode}} and closed it without work. Details: {{.Link}}`,
	},
}

type compiled struct{ subject, email, sms *template.Template }

// Renderer renders messages and builds public tracking links.
type Renderer struct {
	PublicBaseURL string
	Location      *time.Location
	t             map[string]compiled
}

// NewRenderer compiles all templates, failing fast on a bad one.
func NewRenderer(publicBaseURL string, loc *time.Location) (*Renderer, error) {
	if loc == nil {
		loc = time.UTC
	}
	r := &Renderer{PublicBaseURL: strings.TrimRight(publicBaseURL, "/"), Location: loc, t: map[string]compiled{}}
	for name, s := range specs {
		var c compiled
		var err error
		if c.subject, err = template.New(name + ".subject").Parse(s.subject); err != nil {
			return nil, err
		}
		if c.email, err = template.New(name + ".email").Parse(s.email); err != nil {
			return nil, err
		}
		if c.sms, err = template.New(name + ".sms").Parse(s.sms); err != nil {
			return nil, err
		}
		r.t[name] = c
	}
	return r, nil
}

// Known reports whether a template exists.
func (r *Renderer) Known(name string) bool { _, ok := r.t[name]; return ok }

// Render produces the message for a channel ("email" or "sms").
func (r *Renderer) Render(name, channel string, raw json.RawMessage) (Rendered, error) {
	c, ok := r.t[name]
	if !ok {
		return Rendered{}, fmt.Errorf("unknown template %q", name)
	}
	var p Payload
	if err := json.Unmarshal(raw, &p); err != nil {
		return Rendered{}, fmt.Errorf("payload: %w", err)
	}
	if p.TrackingCode == "" {
		return Rendered{}, fmt.Errorf("payload missing trackingCode")
	}
	data := r.view(p)
	switch channel {
	case "email":
		subj, err := exec(c.subject, data)
		if err != nil {
			return Rendered{}, err
		}
		body, err := exec(c.email, data)
		return Rendered{Subject: subj, Body: body}, err
	case "sms":
		body, err := exec(c.sms, data)
		return Rendered{Body: body}, err
	default:
		return Rendered{}, fmt.Errorf("unknown channel %q", channel)
	}
}

type view struct {
	Payload
	What, Where, Due, Link, Resolution string
}

func (r *Renderer) view(p Payload) view {
	v := view{Payload: p, What: describe(p.Category), Link: r.PublicBaseURL + "/?code=" + p.TrackingCode}
	if p.ParkName != nil && *p.ParkName != "" {
		v.Where = " at " + *p.ParkName
	}
	if p.SLADueAtUTC != nil {
		v.Due = p.SLADueAtUTC.In(r.Location).Format("Mon Jan 2, 3:04 PM")
	}
	if p.Resolution != nil {
		v.Resolution = strings.TrimSpace(*p.Resolution)
	}
	return v
}

var categoryText = map[string]string{
	"BrokenPlayEquipment": "broken play equipment",
	"Lighting":            "a lighting problem",
	"Litter":              "litter",
	"Graffiti":            "graffiti",
	"Vandalism":           "vandalism",
	"Irrigation":          "an irrigation problem",
	"Restroom":            "a restroom problem",
	"FallenTree":          "a fallen tree",
	"TrailDamage":         "trail damage",
	"Vegetation":          "overgrown vegetation",
	"Other":               "an issue",
}

func describe(category string) string {
	if s, ok := categoryText[category]; ok {
		return s
	}
	return "an issue"
}

func exec(t *template.Template, data any) (string, error) {
	var b bytes.Buffer
	if err := t.Execute(&b, data); err != nil {
		return "", err
	}
	return strings.TrimSpace(b.String()), nil
}
