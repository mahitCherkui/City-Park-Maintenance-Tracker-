package sender

import (
	"context"
	"errors"
	"testing"

	"github.com/aws/aws-sdk-go-v2/aws"
	"github.com/aws/aws-sdk-go-v2/service/sesv2"
	"github.com/aws/aws-sdk-go-v2/service/sns"
	"github.com/aws/smithy-go"
)

type fakeSES struct {
	in  *sesv2.SendEmailInput
	err error
}

func (f *fakeSES) SendEmail(_ context.Context, in *sesv2.SendEmailInput, _ ...func(*sesv2.Options)) (*sesv2.SendEmailOutput, error) {
	f.in = in
	if f.err != nil {
		return nil, f.err
	}
	return &sesv2.SendEmailOutput{MessageId: aws.String("ses-123")}, nil
}

type fakeSNS struct{ in *sns.PublishInput }

func (f *fakeSNS) Publish(_ context.Context, in *sns.PublishInput, _ ...func(*sns.Options)) (*sns.PublishOutput, error) {
	f.in = in
	return &sns.PublishOutput{MessageId: aws.String("sns-456")}, nil
}

func TestSESBuildsPlainTextEmail(t *testing.T) {
	f := &fakeSES{}
	id, err := SES{Client: f, From: "parks@example.org", ConfigurationSet: "parkops"}.Send(context.Background(),
		Message{Recipient: "a@example.com", Subject: "Hi", Body: "Body"})
	if err != nil || id != "ses-123" {
		t.Fatalf("%v %v", id, err)
	}
	if aws.ToString(f.in.FromEmailAddress) != "parks@example.org" || f.in.Destination.ToAddresses[0] != "a@example.com" ||
		aws.ToString(f.in.Content.Simple.Body.Text.Data) != "Body" || aws.ToString(f.in.ConfigurationSetName) != "parkops" {
		t.Fatalf("unexpected input %+v", f.in)
	}
}

func TestSESRejectionIsPermanentThrottleIsNot(t *testing.T) {
	rejected := &fakeSES{err: &smithy.GenericAPIError{Code: "MessageRejected", Message: "Email address is not verified"}}
	_, err := SES{Client: rejected, From: "x@example.org"}.Send(context.Background(), Message{Recipient: "a@example.com"})
	if !IsPermanent(err) {
		t.Fatalf("MessageRejected should be permanent: %v", err)
	}
	throttled := &fakeSES{err: &smithy.GenericAPIError{Code: "TooManyRequestsException"}}
	_, err = SES{Client: throttled, From: "x@example.org"}.Send(context.Background(), Message{Recipient: "a@example.com"})
	if err == nil || IsPermanent(err) {
		t.Fatalf("throttling should be retried: %v", err)
	}
	if _, err := (SES{Client: &fakeSES{err: errors.New("dial tcp: timeout")}}).Send(context.Background(), Message{}); IsPermanent(err) {
		t.Fatal("network errors should be retried")
	}
}

func TestSNSSendsTransactionalSMS(t *testing.T) {
	f := &fakeSNS{}
	id, err := SNS{Client: f}.Send(context.Background(), Message{Recipient: "+13035550142", Body: "Fixed!"})
	if err != nil || id != "sns-456" {
		t.Fatalf("%v %v", id, err)
	}
	if aws.ToString(f.in.PhoneNumber) != "+13035550142" || aws.ToString(f.in.MessageAttributes["AWS.SNS.SMS.SMSType"].StringValue) != "Transactional" {
		t.Fatalf("unexpected input %+v", f.in)
	}
}

func TestMask(t *testing.T) {
	cases := map[string]string{"jane@example.com": "j***@example.com", "+13035550142": "********0142", "abc": "****"}
	for in, want := range cases {
		if got := Mask(in); got != want {
			t.Errorf("Mask(%q) = %q, want %q", in, got, want)
		}
	}
}

func TestByChannelUnknownIsPermanent(t *testing.T) {
	if _, err := (ByChannel{}).For("sms"); !IsPermanent(err) {
		t.Fatal("missing channel should be a permanent failure")
	}
}
