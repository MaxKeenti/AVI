// The 2D canvas elements that the Convai SDK draws a Unity texture's pixels into, so the browser can capture
// them as a video track (canvas.captureStream). C# side: WebGLTextureCanvasBridge.
var ConvaiVisionCanvasLibrary = {
    $ConvaiVisionCanvas: {
        nextHandle: 1,
        entries: {},
        framebuffer: null,
        framebufferContext: null
    },

    // Returns the canvas's handle, or 0 when the page has no document, already has an element with this id,
    // or gives no 2D context.
    ConvaiVisionCanvas_Create: function (elementIdPtr, width, height) {
        var elementId = UTF8ToString(elementIdPtr);
        if (typeof document === 'undefined' || !document.body || document.getElementById(elementId)) return 0;

        var canvas = document.createElement('canvas');
        canvas.id = elementId;
        canvas.width = width;
        canvas.height = height;
        // In the document, where captureStream is known to deliver its frames, but not on the page: no size,
        // no input, nothing for assistive technology.
        canvas.setAttribute('aria-hidden', 'true');
        canvas.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;opacity:0;pointer-events:none';

        // Opaque: with an alpha channel, a pixel the camera left transparent would be captured as black.
        var context = canvas.getContext('2d', { alpha: false });
        if (!context) return 0;

        document.body.appendChild(canvas);
        var handle = ConvaiVisionCanvas.nextHandle++;
        ConvaiVisionCanvas.entries[handle] = { canvas: canvas, context: context, pixels: null, readable: null };
        return handle;
    },

    ConvaiVisionCanvas_Resize: function (handle, width, height) {
        var entry = ConvaiVisionCanvas.entries[handle];
        if (!entry) return 0;

        entry.canvas.width = width;
        entry.canvas.height = height;
        entry.pixels = null;
        entry.readable = null;
        return 1;
    },

    // pixelsPtr: width * height RGBA pixels in the WebAssembly heap, the picture's top row first. They are
    // drawn through a view, without a copy. A pointer above 2 GB arrives negative. Returns 1 when the frame
    // was drawn.
    ConvaiVisionCanvas_Put: function (handle, pixelsPtr, byteCount, width, height) {
        var entry = ConvaiVisionCanvas.entries[handle];
        if (!entry || entry.canvas.width !== width || entry.canvas.height !== height) return 0;

        try {
            entry.context.putImageData(
                new ImageData(new Uint8ClampedArray(HEAPU8.buffer, pixelsPtr >>> 0, byteCount), width, height), 0, 0);
            return 1;
        } catch (error) {
            // Bytes that do not fit the size, or a heap the browser will not make an ImageData of (a shared
            // one): the caller reports it once.
            return 0;
        }
    },

    // Draws a texture of the player's own WebGL context: an 8-bit RGBA texture of the canvas's size, its first
    // row the picture's top row. The pixels are read straight into memory of the page and never enter the
    // WebAssembly heap. Call it at the start of a frame, before the frame's own drawing is under way: the
    // read waits for whatever the GPU has still to do for this context. Returns 1 when the frame was drawn.
    ConvaiVisionCanvas_DrawTexture: function (handle, textureId, width, height) {
        var entry = ConvaiVisionCanvas.entries[handle];
        if (!entry || entry.canvas.width !== width || entry.canvas.height !== height) return 0;

        var gl = typeof GLctx === 'undefined' ? null : GLctx;
        var texture = gl && typeof GL !== 'undefined' ? GL.textures[textureId] : null;
        if (!texture || typeof gl.readPixels !== 'function' || typeof gl.READ_FRAMEBUFFER === 'undefined' ||
            (gl.isContextLost && gl.isContextLost())) return 0;

        var byteCount = width * height * 4;
        if (!entry.pixels || entry.pixels.length !== byteCount) entry.pixels = new Uint8ClampedArray(byteCount);
        if (!ConvaiVisionCanvas.framebuffer || ConvaiVisionCanvas.framebufferContext !== gl ||
            !gl.isFramebuffer(ConvaiVisionCanvas.framebuffer)) {
            // Restoration keeps the context object but invalidates its framebuffer and texture checks.
            ConvaiVisionCanvas.framebuffer = gl.createFramebuffer();
            ConvaiVisionCanvas.framebufferContext = gl;
            for (var key in ConvaiVisionCanvas.entries) ConvaiVisionCanvas.entries[key].readable = null;
        }
        if (!ConvaiVisionCanvas.framebuffer) return 0;

        // The player keeps its own record of what is bound: everything that is changed here is put back.
        var readFramebuffer = gl.getParameter(gl.READ_FRAMEBUFFER_BINDING);
        var packBuffer = gl.getParameter(gl.PIXEL_PACK_BUFFER_BINDING);
        var rowLength = gl.getParameter(gl.PACK_ROW_LENGTH);
        var skipPixels = gl.getParameter(gl.PACK_SKIP_PIXELS);
        var skipRows = gl.getParameter(gl.PACK_SKIP_ROWS);
        var drawn = 0;
        try {
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, ConvaiVisionCanvas.framebuffer);
            gl.framebufferTexture2D(gl.READ_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
            if (packBuffer) gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
            if (rowLength) gl.pixelStorei(gl.PACK_ROW_LENGTH, 0);
            if (skipPixels) gl.pixelStorei(gl.PACK_SKIP_PIXELS, 0);
            if (skipRows) gl.pixelStorei(gl.PACK_SKIP_ROWS, 0);
            // Asked once for a texture and not for every frame of it: the answer waits for the GPU process.
            if (entry.readable !== texture &&
                gl.checkFramebufferStatus(gl.READ_FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE) entry.readable = texture;
            if (entry.readable === texture) {
                gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(entry.pixels.buffer));
                entry.context.putImageData(new ImageData(entry.pixels, width, height), 0, 0);
                drawn = 1;
            }
        } catch (error) {
            drawn = 0;
        } finally {
            // The texture is not kept attached: the player may release it at any time.
            gl.framebufferTexture2D(gl.READ_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, null, 0);
            if (skipRows) gl.pixelStorei(gl.PACK_SKIP_ROWS, skipRows);
            if (skipPixels) gl.pixelStorei(gl.PACK_SKIP_PIXELS, skipPixels);
            if (rowLength) gl.pixelStorei(gl.PACK_ROW_LENGTH, rowLength);
            if (packBuffer) gl.bindBuffer(gl.PIXEL_PACK_BUFFER, packBuffer);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, readFramebuffer);
        }

        return drawn;
    },

    ConvaiVisionCanvas_Remove: function (handle) {
        var entry = ConvaiVisionCanvas.entries[handle];
        if (!entry) return;

        delete ConvaiVisionCanvas.entries[handle];
        if (entry.canvas.parentNode) entry.canvas.parentNode.removeChild(entry.canvas);
        // Lets the browser free the canvas's pixels now and not when the element is collected.
        entry.canvas.width = 0;
        entry.canvas.height = 0;
        entry.pixels = null;
        entry.readable = null;
    }
};

autoAddDeps(ConvaiVisionCanvasLibrary, '$ConvaiVisionCanvas');
mergeInto(LibraryManager.library, ConvaiVisionCanvasLibrary);
