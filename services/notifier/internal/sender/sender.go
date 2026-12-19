// Package sender delivers rendered messages: Amazon SES for email, Amazon SNS for SMS, or a
// log-only sender for development that never contacts anyone.
package sender

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"log/slog"
	"strings"

	"github.com/aws/aws-sdk-go-v2/aws"
	"github.com/aws/aws-sdk-go-v2/service/sesv2"
	sestypes "github.com/aws/aws-sdk-go-v2/service/sesv2/types"
	"github.com/aws/aws-sdk-go-v2/service/sns"
	snstypes "github.com/aws/aws-sdk-go-v2/service/sns/types"
	"github.com/aws/smithy-go"
)

// Message is what a Sender delivers.
type Message struct {
	ID        int64
	Recipient string
	Subject   string
	Body      string
}

// Sender delivers one message and returns the provider's message id.
type Sender interface {
	Send(ctx context.Context, m Message) (string, error)
}

// PermanentError marks failures that retrying cannot fix (bad address, rejected content).
type PermanentError struct{ Err error }

func (e PermanentError) Error() string { return "permanent: " + e.Err.Error() }
func (e PermanentError) Unwrap() error { return e.Err }

// IsPermanent reports whether err should not be retried.
func IsPermanent(err error) bool {
	var p PermanentError
	return errors.As(err, &p)
}

// ---- Log sender (development) ---------------------------------------------------------------

// Log writes messages to the structured log with the recipient masked.
type Log struct{ Logger *slog.Logger }

func (l Log) Send(_ context.Context, m Message) (string, error) {
	l.Logger.Info("notification (log sender, not delivered)", "id", m.ID, "to", Mask(m.Recipient), "subject", m.Subject, "body", m.Body)
	b := make([]byte, 8)
	_, _ = rand.Read(b)
	return "log-" + hex.EncodeToString(b), nil
}

// Mask hides most of an address so logs never hold full resident contact details.
func Mask(addr string) string {
	if at := strings.IndexByte(addr, '@'); at > 0 {
		return addr[:1] + "***" + addr[at:]
	}
	if len(addr) > 4 {
		return strings.Repeat("*", len(addr)-4) + addr[len(addr)-4:]
	}
	return "****"
}

// ---- SES (email) ----------------------------------------------------------------------------

// SESAPI is the subset of the SES v2 client used.
type SESAPI interface {
	SendEmail(ctx context.Context, in *sesv2.SendEmailInput, opts ...func(*sesv2.Options)) (*sesv2.SendEmailOutput, error)
}

// SES sends plain-text email from a verified identity.
type SES struct {
	Client           SESAPI
	From             string
	ConfigurationSet string // optional, for bounce/complaint tracking
}

func (s SES) Send(ctx context.Context, m Message) (string, error) {
	in := &sesv2.SendEmailInput{
		FromEmailAddress: aws.String(s.From),
		Destination:      &sestypes.Destination{ToAddresses: []string{m.Recipient}},
		Content: &sestypes.EmailContent{Simple: &sestypes.Message{
			Subject: &sestypes.Content{Data: aws.String(m.Subject), Charset: aws.String("UTF-8")},
			Body:    &sestypes.Body{Text: &sestypes.Content{Data: aws.String(m.Body), Charset: aws.String("UTF-8")}},
		}},
	}
	if s.ConfigurationSet != "" {
		in.ConfigurationSetName = aws.String(s.ConfigurationSet)
	}
	out, err := s.Client.SendEmail(ctx, in)
	if err != nil {
		return "", classify(err, "MessageRejected", "BadRequestException", "NotFoundException")
	}
	return aws.ToString(out.MessageId), nil
}

// ---- SNS (SMS) ------------------------------------------------------------------------------

// SNSAPI is the subset of the SNS client used.
type SNSAPI interface {
	Publish(ctx context.Context, in *sns.PublishInput, opts ...func(*sns.Options)) (*sns.PublishOutput, error)
}

// SNS sends transactional SMS directly to E.164 phone numbers.
type SNS struct {
	Client   SNSAPI
	SenderID string // optional alphanumeric sender id where supported
}

func (s SNS) Send(ctx context.Context, m Message) (string, error) {
	attrs := map[string]snstypes.MessageAttributeValue{
		"AWS.SNS.SMS.SMSType": {DataType: aws.String("String"), StringValue: aws.String("Transactional")},
	}
	if s.SenderID != "" {
		attrs["AWS.SNS.SMS.SenderID"] = snstypes.MessageAttributeValue{DataType: aws.String("String"), StringValue: aws.String(s.SenderID)}
	}
	out, err := s.Client.Publish(ctx, &sns.PublishInput{PhoneNumber: aws.String(m.Recipient), Message: aws.String(m.Body), MessageAttributes: attrs})
	if err != nil {
		return "", classify(err, "InvalidParameter", "InvalidParameterValue", "OptedOut")
	}
	return aws.ToString(out.MessageId), nil
}

func classify(err error, permanentCodes ...string) error {
	var apiErr smithy.APIError
	if errors.As(err, &apiErr) {
		for _, c := range permanentCodes {
			if apiErr.ErrorCode() == c {
				return PermanentError{fmt.Errorf("%s: %s", apiErr.ErrorCode(), apiErr.ErrorMessage())}
			}
		}
	}
	return err
}

// ---- Router ---------------------------------------------------------------------------------

// ByChannel routes to a Sender per channel ("email", "sms").
type ByChannel map[string]Sender

// For returns the sender for a channel, or a permanent error if the channel is unsupported.
func (b ByChannel) For(channel string) (Sender, error) {
	if s, ok := b[channel]; ok {
		return s, nil
	}
	return nil, PermanentError{fmt.Errorf("no sender configured for channel %q", channel)}
}
