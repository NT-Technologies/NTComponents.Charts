import type { ChartDotNetReference } from './ChartDotNetReference.js';

const ON_THEME_CHANGED = 'OnThemeChanged';
const ON_NATIVE_WHEEL = 'OnNativeWheel';
const ON_REDUCED_MOTION_CHANGED = 'OnReducedMotionChanged';

/** [left, top, right, bottom] in CSS pixels relative to the chart element. */
type ScrollRegion = readonly [number, number, number, number];

export function getDevicePixelRatio(): number {
    return window.devicePixelRatio || 1;
}

export function getThemeColors(colorNames: readonly string[]): Record<string, string | null | undefined> {
    return Object.fromEntries(colorNames.map(name => [
        name,
        window.NTComponents.getColorValueFromEnumName(name)
    ]));
}

export function initializeChart(element: HTMLElement | null, dotNetHelper: ChartDotNetReference, preventDefault: boolean): { dispose(): void; updateInteractions(preventDefault: boolean): void; setScrollRegion(region: ScrollRegion | null): void } {
    const controller = new AbortController();
    let disposed = false;
    let moveFrame = 0;
    let moveInFlight = false;
    let pendingMove: MouseEvent | null = null;
    let intersecting = true;
    let size = '';
    let lastViewport = '';

    const notifyViewport = async (): Promise<void> => {
        const visible = intersecting && document.visibilityState !== 'hidden';
        const density = getDevicePixelRatio();
        const viewport = `${visible}:${density}:${size}`;
        if (disposed || viewport === lastViewport) {
            return;
        }
        lastViewport = viewport;
        try {
            await dotNetHelper.invokeMethodAsync('OnNativeViewportChanged', visible, density);
        } catch {
            // The chart has been disposed.
        }
    };

    const sendMove = async (): Promise<void> => {
        if (disposed || moveInFlight || pendingMove === null) {
            return;
        }
        const event = pendingMove;
        pendingMove = null;
        moveInFlight = true;
        try {
            await dotNetHelper.invokeMethodAsync('OnNativeMouseMove', {
                offsetX: event.offsetX, offsetY: event.offsetY,
                clientX: event.clientX, clientY: event.clientY,
                button: event.button, buttons: event.buttons,
                ctrlKey: event.ctrlKey, shiftKey: event.shiftKey,
                altKey: event.altKey, metaKey: event.metaKey
            });
        } catch {
            // The chart has been disposed.
        } finally {
            moveInFlight = false;
            if (pendingMove !== null && !disposed) {
                scheduleMove();
            }
        }
    };

    const scheduleMove = (): void => {
        if (moveFrame === 0) {
            moveFrame = window.requestAnimationFrame(() => {
                moveFrame = 0;
                void sendMove();
            });
        }
    };

    const flushMove = (): void => {
        if (moveFrame !== 0) {
            window.cancelAnimationFrame(moveFrame);
            moveFrame = 0;
        }
        void sendMove();
    };

    element?.addEventListener('mousemove', event => {
        pendingMove = event;
        scheduleMove();
    }, { signal: controller.signal });
    element?.addEventListener('mousedown', flushMove, { capture: true, signal: controller.signal });
    element?.addEventListener('mouseup', flushMove, { capture: true, signal: controller.signal });
    element?.addEventListener('click', flushMove, { capture: true, signal: controller.signal });
    element?.addEventListener('mouseleave', () => {
        pendingMove = null;
        if (moveFrame !== 0) {
            window.cancelAnimationFrame(moveFrame);
            moveFrame = 0;
        }
    }, { signal: controller.signal });

    const intersection = typeof IntersectionObserver === 'undefined' ? null : new IntersectionObserver(entries => {
        intersecting = entries[0]?.isIntersecting ?? false;
        void notifyViewport();
    });
    const resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(entries => {
        const rect = entries[0]?.contentRect;
        size = `${rect?.width ?? 0}:${rect?.height ?? 0}`;
        void notifyViewport();
    });
    if (element) {
        intersection?.observe(element);
        resize?.observe(element);
    }
    document.addEventListener('visibilitychange', () => { void notifyViewport(); }, { signal: controller.signal });

    let densityQuery: MediaQueryList | null = null;
    const watchDensity = (): void => {
        densityQuery?.removeEventListener('change', onDensityChange);
        densityQuery = window.matchMedia?.(`(resolution: ${getDevicePixelRatio()}dppx)`) ?? null;
        densityQuery?.addEventListener('change', onDensityChange);
    };
    const onDensityChange = (): void => {
        watchDensity();
        void notifyViewport();
    };
    watchDensity();

    // Honour prefers-reduced-motion: report it once when set and whenever it changes.
    const motionQuery = window.matchMedia?.('(prefers-reduced-motion: reduce)') ?? null;
    const notifyReducedMotion = async (): Promise<void> => {
        try {
            await dotNetHelper.invokeMethodAsync(ON_REDUCED_MOTION_CHANGED, motionQuery?.matches ?? false);
        } catch {
            // The chart or its Blazor circuit has been disposed.
        }
    };
    const onMotionChange = (): void => { void notifyReducedMotion(); };
    motionQuery?.addEventListener('change', onMotionChange);
    if (motionQuery?.matches) {
        void notifyReducedMotion();
    }
    const notifyThemeChanged = async (): Promise<void> => {
        try {
            await dotNetHelper.invokeMethodAsync(ON_THEME_CHANGED);
        } catch {
            // The chart or its Blazor circuit has been disposed.
        }
    };
    const themeApplied = (): boolean => !!window.NTComponents.getColorValueFromEnumName('Primary');
    let waitingForTheme = false;
    // A theme stylesheet that is still loading (at start-up, or mid-swap when a theme event fires) leaves the color variables empty.
    // Wait for it in the capture phase, because resource load events do not bubble, and refresh once its colors apply.
    const onResourceLoad = (): void => {
        if (waitingForTheme && themeApplied()) {
            waitingForTheme = false;
            document.removeEventListener('load', onResourceLoad, { capture: true });
            void notifyThemeChanged();
        }
    };
    const refreshWhenThemeApplies = (): void => {
        if (themeApplied()) {
            void notifyThemeChanged();
        }
        else if (!waitingForTheme) {
            waitingForTheme = true;
            document.addEventListener('load', onResourceLoad, { capture: true, signal: controller.signal });
        }
    };
    document.addEventListener('nt-theme-changed', refreshWhenThemeApplies, { signal: controller.signal });
    if (!themeApplied()) {
        refreshWhenThemeApplies();
    }

    // A legend that scrolls: wheel events over it must not scroll the page.
    let scrollRegion: ScrollRegion | null = null;
    element?.addEventListener('wheel', async event => {
        flushMove();
        const inScrollRegion = scrollRegion !== null
            && event.offsetX >= scrollRegion[0] && event.offsetY >= scrollRegion[1]
            && event.offsetX <= scrollRegion[2] && event.offsetY <= scrollRegion[3];
        if (preventDefault || inScrollRegion) {
            event.preventDefault();
        }
        try {
            await dotNetHelper.invokeMethodAsync(ON_NATIVE_WHEEL, {
                offsetX: event.offsetX,
                offsetY: event.offsetY,
                deltaX: event.deltaX,
                deltaY: event.deltaY,
                ctrlKey: event.ctrlKey,
                shiftKey: event.shiftKey,
                altKey: event.altKey,
                metaKey: event.metaKey
            });
        } catch {
            // The chart or its Blazor circuit has been disposed.
        }
    }, { passive: false, signal: controller.signal });

    return {
        updateInteractions: value => { preventDefault = value; },
        setScrollRegion: region => { scrollRegion = region; },
        dispose: () => {
            disposed = true;
            controller.abort();
            intersection?.disconnect();
            resize?.disconnect();
            densityQuery?.removeEventListener('change', onDensityChange);
            motionQuery?.removeEventListener('change', onMotionChange);
            if (moveFrame !== 0) {
                window.cancelAnimationFrame(moveFrame);
            }
            pendingMove = null;
        }
    };
}

/** Distance (CSS px) between a tooltip and the viewport edge, and between a rich tooltip and the pointer. */
const VIEWPORT_MARGIN = 8;
const RICH_OFFSET = 16;

/**
 * Places a tooltip of the given size next to the pointer, in viewport coordinates. A rich tooltip sits above and right of
 * the pointer and flips left or below when the viewport has no room; a plain tooltip is centered above it and flips below.
 * The result is then kept inside the viewport.
 */
export function placeTooltip(variant: string, x: number, y: number, width: number, height: number, viewportWidth: number, viewportHeight: number): [number, number] {
    let left: number;
    let top: number;
    if (variant === 'plain') {
        left = x - (width / 2);
        top = y - height - 12;
        if (top < VIEWPORT_MARGIN) {
            top = y + 20;
        }
    }
    else {
        left = x + RICH_OFFSET;
        top = y - RICH_OFFSET - height;
        if (left + width > viewportWidth - VIEWPORT_MARGIN) {
            left = x - RICH_OFFSET - width;
        }
        if (top < VIEWPORT_MARGIN) {
            top = y + RICH_OFFSET;
        }
    }

    const clamp = (value: number, size: number, extent: number): number => Math.max(VIEWPORT_MARGIN, Math.min(value, extent - VIEWPORT_MARGIN - size));
    return [clamp(left, width, viewportWidth), clamp(top, height, viewportHeight)];
}

/**
 * A chart tooltip shown in the top layer, so no chart edge, overflow or stacking context clips it. Blazor renders its content
 * and sets data-open; this element opens the popover and follows the pointer over its chart's canvas.
 */
if (typeof customElements !== 'undefined' && !customElements.get('nt-chart-tooltip')) {
    customElements.define('nt-chart-tooltip', class extends HTMLElement {
        static observedAttributes = ['data-open'];
        private controller: AbortController | null = null;
        private resize: ResizeObserver | null = null;
        private x = 0;
        private y = 0;

        connectedCallback(): void {
            this.controller = new AbortController();
            this.closest('.nt-chart')?.querySelector('.nt-chart-canvas-host')?.addEventListener('mousemove', event => {
                const pointer = event as MouseEvent;
                this.x = pointer.clientX;
                this.y = pointer.clientY;
                this.place();
            }, { signal: this.controller.signal });
            // New content changes the size, which can need a flip.
            this.resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => this.place());
            this.resize?.observe(this);
            this.attributeChangedCallback();
        }

        disconnectedCallback(): void {
            this.controller?.abort();
            this.resize?.disconnect();
            this.setOpen(false);
        }

        attributeChangedCallback(): void {
            if (this.isConnected) {
                this.setOpen(this.hasAttribute('data-open'));
                this.place();
            }
        }

        private setOpen(open: boolean): void {
            if (typeof this.showPopover !== 'function' || this.matches(':popover-open') === open) {
                return;
            }
            open ? this.showPopover() : this.hidePopover();
        }

        private place(): void {
            if (!this.hasAttribute('data-open')) {
                return;
            }
            const viewport = document.documentElement;
            const [left, top] = placeTooltip(this.dataset['variant'] ?? 'rich', this.x, this.y, this.offsetWidth, this.offsetHeight, viewport.clientWidth, viewport.clientHeight);
            this.style.left = `${left}px`;
            this.style.top = `${top}px`;
        }
    });
}
