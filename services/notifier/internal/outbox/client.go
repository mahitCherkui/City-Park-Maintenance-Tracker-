// Package outbox is the client for the API's internal notification queue
// (/internal/notifications/claim and /{id}/result).
package outbox

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
)

// Message is one claimed notification.
type Message struct {
	ID        int64           `json:"id"`
	Channel   string          `json:"channel"` // "email" | "sms"
	Recipient string          `json:"recipient"`
	Template  string          `json:"template"`
	Payload   json.RawMessage `json:"payload"`
	Attempt   int             `json:"attempt"`
}

// Result is reported back after a delivery attempt.
type Result struct {
	Success           bool   `json:"success"`
	ProviderMessageID string `json:"providerMessageId,omitempty"`
	Error             string `json:"error,omitempty"`
	Permanent         bool   `json:"permanent"`
}

// Client talks to the API over the private Docker network.
type Client struct {
	BaseURL string
	Token   string
	HTTP    *http.Client
}

// New returns a client with sane timeouts.
func New(baseURL, token string) *Client {
	return &Client{BaseURL: strings.TrimRight(baseURL, "/"), Token: token, HTTP: &http.Client{Timeout: 15 * time.Second}}
}

// Claim leases up to max messages.
func (c *Client) Claim(ctx context.Context, max int) ([]Message, error) {
	var out []Message
	err := c.post(ctx, "/internal/notifications/claim", map[string]int{"max": max}, &out)
	return out, err
}

// Report records the outcome of a delivery attempt.
func (c *Client) Report(ctx context.Context, id int64, r Result) error {
	return c.post(ctx, fmt.Sprintf("/internal/notifications/%d/result", id), r, nil)
}

func (c *Client) post(ctx context.Context, path string, body, out any) error {
	b, err := json.Marshal(body)
	if err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, c.BaseURL+path, bytes.NewReader(b))
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("X-Internal-Token", c.Token)
	resp, err := c.HTTP.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode/100 != 2 {
		snippet, _ := io.ReadAll(io.LimitReader(resp.Body, 512))
		return fmt.Errorf("POST %s: %s: %s", path, resp.Status, bytes.TrimSpace(snippet))
	}
	if out == nil {
		_, _ = io.Copy(io.Discard, resp.Body)
		return nil
	}
	return json.NewDecoder(resp.Body).Decode(out)
}
