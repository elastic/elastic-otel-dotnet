# Cross-EDOT conformance cases

These files are copied unchanged from the cross-EDOT SDK specifications in `elastic/opentelemetry-dev`. The tests that read them check that EDOT .NET produces the results the specifications define. Do not edit them here: update them from the source, and record the new commit below.

| File | Source | Commit |
|---|---|---|
| `http_request_body_capture_examples.json` | `docs/edot-sdk/http-request-body-capture/examples.json` | `1e7a947` |
| `wildcard_patterns_tests.json` | `docs/edot-sdk/configuration/wildcard_patterns_tests.json` | `a141d6b` |
| `comma_separated_lists_tests.json` | `docs/edot-sdk/configuration/comma_separated_lists_tests.json` | `a141d6b` |

`comma_separated_lists_tests.json` also holds `declarative_cases`. EDOT .NET reads no declarative configuration for these options, so the tests run only its comma-separated `cases`.
