// First-party, coarse page statistics for the public website only.
(() => {
  "use strict";
  const origin = "https://linienlage.jnstbr.com";
  const api = "https://vinyl.jnstbr.com/api/analytics";
  const allowed = new Set(["journey", "departures", "plans", "alerts"]);
  let lastView;
  const isHere = () => window.location.origin === origin;
  const privacyRequested = () =>
    navigator.globalPrivacyControl === true ||
    [navigator.doNotTrack, window.doNotTrack, navigator.msDoNotTrack]
      .some(value => /^(?:1|yes)$/i.test(String(value)));
  const matchesDomain = (host, domain) => host === domain || host.endsWith("." + domain);
  const sourceCategory = () => {
    if (!document.referrer) return "direct";
    try {
      const url = new URL(document.referrer);
      if (url.protocol !== "https:" && url.protocol !== "http:") return "external";
      const host = url.hostname.toLowerCase();
      if (matchesDomain(host, "jnstbr.com")) return "internal";
      if (["google.com", "google.at", "google.de", "bing.com", "duckduckgo.com", "yahoo.com", "ecosia.org", "startpage.com"].some(domain => matchesDomain(host, domain))) return "search";
      if (["facebook.com", "instagram.com", "reddit.com", "tiktok.com", "x.com", "twitter.com", "linkedin.com", "youtube.com", "mastodon.social", "bsky.app"].some(domain => matchesDomain(host, domain))) return "social";
      return "external";
    } catch { return "external"; }
  };
  const deviceClass = () => {
    // Only the broad category is sent; no raw UA, screen dimensions or fingerprint.
    const ua = navigator.userAgent || "";
    if (/iPad|Tablet|Kindle|Silk/i.test(ua) || (/Android/i.test(ua) && !/Mobile/i.test(ua))) return "tablet";
    if (/iPhone|iPod|Android|Windows Phone|Mobile/i.test(ua) || navigator.userAgentData?.mobile === true) return "mobile";
    return /Windows|Macintosh|Linux|X11|CrOS/i.test(ua) ? "desktop" : "unknown";
  };
  const record = view => {
    if (!isHere() || !allowed.has(view) || lastView === view) return;
    const source = lastView === undefined ? sourceCategory : () => "internal";
    lastView = view;
    if (privacyRequested()) return;
    try {
      // Fire and forget: analytics is never a prerequisite for the actual app.
      void fetch(api + "/view", {
        method: "POST",
        credentials: "omit",
        mode: "cors",
        cache: "no-store",
        referrerPolicy: "no-referrer",
        headers: {"Content-Type": "text/plain;charset=UTF-8"},
        body: JSON.stringify({view, referrer: source(), device: deviceClass()})
      }).catch(() => {});
    } catch { /* Optional, never block UI. */ }
  };
  const isOwner = async () => {
    if (!isHere()) return false;
    try {
      const response = await fetch(api + "/owner", {
        method: "GET",
        credentials: "include",
        mode: "cors",
        cache: "no-store",
        redirect: "error",
        referrerPolicy: "no-referrer"
      });
      if (!response.ok) return false;
      const result = await response.json();
      return result?.owner === true;
    } catch { return false; }
  };
  window.linienlageAnalytics = Object.freeze({record, isOwner});
})();
