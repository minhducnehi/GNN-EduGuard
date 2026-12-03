(() => {
    const room = document.getElementById('room');
    const status = document.getElementById('status');
    const raw = new URLSearchParams(location.search).get('returnUrl') || '/';
    let destination = '/';
    try {
        const url = new URL(raw, location.origin);
        if (url.origin === location.origin && !url.pathname.toLowerCase().startsWith('/waiting-room'))
            destination = url.pathname + url.search;
    } catch { /* keep local default */ }
    async function poll() {
        let delay = 15000 + Math.random() * 5000;
        try {
            const response = await fetch('/waiting-room/status', { cache: 'no-store', credentials: 'same-origin' });
            if (response.status === 429) {
                delay = Math.max(5, Number(response.headers.get('Retry-After')) || 15) * 1000;
                status.textContent = 'Hệ thống đang bận. Đang giữ trang để thử lại…';
            } else {
                const data = await response.json();
                if (data.admitted) { location.replace(destination); return; }
                delay = Math.min(60, Math.max(15, (data.roomsAhead || 1) * 5)) * 1000 + Math.random() * 5000;
                room.textContent = data.full ? 'Phòng chờ hiện đã đầy' : `Phòng ${data.room} · tối đa 100 phiên`;
                status.textContent = data.full ? 'Trang sẽ tự thử lại sau ít giây.' : `Còn ${data.roomsAhead} phòng trước bạn. Vui lòng giữ trang mở.`;
            }
        } catch { status.textContent = 'Đang kết nối lại. Vui lòng giữ trang mở.'; }
        setTimeout(poll, delay);
    }
    setTimeout(poll, Math.random() * 1500);
})();
