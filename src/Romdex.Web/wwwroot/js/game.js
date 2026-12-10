// A game's page: the reader's language, and its description scrolling through itself. Its rows that scroll sideways
// are carousel.js's.
window.romdexGame = {
    language: () => navigator.language,

    // Brings a row a link points to into view, such as one DLC of a game.
    reveal: id => document.getElementById(id)?.scrollIntoView({ block: 'center' }),

    // A description longer than its room scrolls down slowly on its own, holds at the end, fades out and back in at the
    // top, and goes round again. Pointing at it, scrolling it, or the keyboard in it stops that for a few seconds, and it
    // goes on from wherever it was left. Not at all where motion is to be kept down: it's an ordinary scrolling box.
    autoScroll: element => {
        if (!element)
            return;
        if (element._autoScroll) {
            element._autoScroll.restart();
            return;
        }
        const speed = 18, startAfter = 3000, holdAtEnd = 2000, fade = 450, resumeAfter = 4000;
        const reduce = matchMedia('(prefers-reduced-motion: reduce)');
        let position = 0, expected = null, phase = 'wait', until = performance.now() + startAfter, last = null;
        let hovered = false, pausedUntil = 0, paused = false;

        const set = value => {
            element.scrollTop = value;
            expected = element.scrollTop;
        };
        const pause = () => {
            pausedUntil = performance.now() + resumeAfter;
            if (phase === 'fade') {
                element.classList.remove('fading');
                phase = 'scroll';
            }
        };
        element.addEventListener('pointerenter', () => { hovered = true; pause(); });
        element.addEventListener('pointerleave', () => { hovered = false; pause(); });
        for (const name of ['wheel', 'touchstart', 'pointerdown', 'keydown', 'focusin'])
            element.addEventListener(name, pause, { passive: true });
        element.addEventListener('scroll', () => {
            element.classList.toggle('scrolled', element.scrollTop > 1);
            // Scrolled by hand, not by this: it goes on from there.
            if (expected !== null && Math.abs(element.scrollTop - expected) > 2) {
                position = element.scrollTop;
                expected = null;
                pause();
            }
        }, { passive: true });

        const frame = now => {
            if (!element.isConnected) {
                delete element._autoScroll;
                return;
            }
            requestAnimationFrame(frame);
            const seconds = last === null ? 0 : Math.min(now - last, 100) / 1000;
            last = now;
            const room = element.scrollHeight - element.clientHeight;
            element.classList.toggle('scrolls', room > 2);
            // Faded at the foot only while there's more below.
            element.classList.toggle('at-end', element.scrollTop >= room - 1);
            if (reduce.matches || room <= 2)
                return;
            if (hovered || element.matches(':focus-visible') || now < pausedUntil) {
                paused = true;
                return;
            }
            if (paused) {
                // Going on from where it was left: down from there, or holding if that's the end.
                paused = false;
                position = element.scrollTop;
                if (position >= room - 1) {
                    phase = 'hold';
                    until = now + holdAtEnd;
                } else if (phase !== 'wait') {
                    phase = 'scroll';
                }
            }
            if (phase === 'wait' && now >= until) {
                phase = 'scroll';
            } else if (phase === 'scroll') {
                position = Math.min(room, position + speed * seconds);
                set(position);
                if (position >= room) {
                    phase = 'hold';
                    until = now + holdAtEnd;
                }
            } else if (phase === 'hold' && now >= until) {
                phase = 'fade';
                until = now + fade;
                element.classList.add('fading');
            } else if (phase === 'fade' && now >= until) {
                position = 0;
                set(0);
                element.classList.remove('fading');
                phase = 'wait';
                until = now + startAfter;
            }
        };
        element._autoScroll = {
            restart: () => {
                position = 0;
                set(0);
                element.classList.remove('fading');
                phase = 'wait';
                until = performance.now() + startAfter;
            },
        };
        requestAnimationFrame(frame);
    },
};
