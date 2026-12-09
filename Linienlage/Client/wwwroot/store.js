globalThis.linienlage = {
  read() {
    try {
      const rows = JSON.parse(localStorage.getItem('linienlage.watch.v1') ?? '[]');
      return Array.isArray(rows) ? rows.filter(w => w && typeof w.line==='string' && Number.isInteger(w.from) && Number.isInteger(w.to)).slice(0,12) : [];
    } catch { return []; }
  },
  write(rows) { localStorage.setItem('linienlage.watch.v1', JSON.stringify(rows.slice(0,12))); }
};
