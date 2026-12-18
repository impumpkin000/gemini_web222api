**Gemini Web to OpenAI API Proxy**

**Features**
- Single-file execution — no installation, configuration, or Docker required
- Supports file inputs
- Supports image generation
- Supports multi-account load balancing

**Notes**
- Internal cookie refreshes can fail; using a Chrome extension to maintain them and keeping the Gemini window open is recommended
- Gemini Web enables search by default and cannot be disabled, which can make responses slower
- Built on a legacy web endpoint, so requests may queue for tens of seconds up to over ten minutes
- Recommended workflow: open Gemini in an Incognito window, sign in to the target account(s), enable the Chrome extension for syncing, and keep the Gemini window open at all times
- To enable in Incognito: right-click the Chrome extension icon → **Manage extensions** → **Allow in incognito**
- Sync cookies locally only, store them securely, and do not upload or share them
