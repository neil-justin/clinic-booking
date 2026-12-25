import http from 'k6/http';
import { check } from 'k6';

const baseUrl = __ENV.BASE_URL || 'http://127.0.0.1:8080';
const date = __ENV.LOAD_DATE || new Date(Date.now() + 7 * 24 * 3600 * 1000).toISOString().slice(0, 10);
const doctorId = '11111111-1111-1111-1111-111111111111';

const profiles = {
  load: {
    scenarios: {
      slot_search: {
        executor: 'constant-vus',
        vus: 5,
        duration: '10s',
      },
    },
    thresholds: {
      http_req_failed: ['rate<0.005'],
      http_req_duration: ['p(95)<500'],
    },
  },
  soak: {
    scenarios: {
      slot_search_soak: {
        executor: 'constant-vus',
        vus: 5,
        duration: __ENV.SOAK_DURATION || '10m',
      },
    },
    thresholds: {
      http_req_failed: ['rate<0.005'],
      http_req_duration: ['p(95)<500'],
    },
  },
  spike: {
    scenarios: {
      slot_search_spike: {
        executor: 'ramping-vus',
        startVUs: 0,
        gracefulRampDown: '5s',
        stages: [
          { duration: __ENV.SPIKE_RAMP || '15s', target: 60 },
          { duration: __ENV.SPIKE_HOLD || '30s', target: 60 },
          { duration: __ENV.SPIKE_FALL || '15s', target: 0 },
        ],
      },
    },
    thresholds: {
      http_req_failed: ['rate<0.01'],
      http_req_duration: ['p(95)<1000'],
    },
  },
};

const profileName = __ENV.LOAD_PROFILE || 'load';
const profile = profiles[profileName];
if (!profile) throw new Error(`unknown LOAD_PROFILE: ${profileName}`);

export const options = profile;

export default function () {
  const response = http.get(`${baseUrl}/v1/slots?date=${date}&doctorId=${doctorId}`);
  check(response, { 'status is 200': (res) => res.status === 200 });
}
