package com.xrobotoolkit.video;

import android.opengl.GLES11Ext;
import android.opengl.GLES30;
import android.util.Log;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;

/**
 * Copies the SurfaceTexture external OES image into a Unity-owned GL_TEXTURE_2D through
 * a private FBO. Must only be called on the thread that owns Unity's GL context
 * (the Unity main thread when Android multithreaded rendering is disabled, as in this
 * project). Geometry and texture coordinates intentionally match the previous vendor
 * com.picoxr.fbolibrary blit so on-screen orientation is unchanged.
 */
final class OesFboBlitter {
    private static final String TAG = "XRoboOesFboBlitter";

    private static final String VERTEX_SHADER =
            "#version 300 es\n"
            + "in vec4 a_Position;\n"
            + "in vec2 a_TexCoord;\n"
            + "out vec2 v_TexCoord;\n"
            + "void main() {\n"
            + "  gl_Position = a_Position;\n"
            + "  v_TexCoord = a_TexCoord;\n"
            + "}\n";

    private static final String FRAGMENT_SHADER =
            "#version 300 es\n"
            + "#extension GL_OES_EGL_image_external_essl3 : require\n"
            + "precision mediump float;\n"
            + "in vec2 v_TexCoord;\n"
            + "out vec4 fragColor;\n"
            + "uniform samplerExternalOES s_Texture;\n"
            + "void main() {\n"
            + "  fragColor = texture(s_Texture, v_TexCoord);\n"
            + "}\n";

    // Interleaved [x, y, u, v] triangle strip (identical to the vendor fbolibrary quad).
    private static final float[] QUAD = new float[] {
        -1f, 1f, 0f, 0f,
        1f, 1f, 1f, 0f,
        -1f, -1f, 0f, 1f,
        1f, -1f, 1f, 1f,
    };

    private int oesTextureId;
    private int program;
    private int positionLoc;
    private int texCoordLoc;
    private int samplerLoc;
    private int framebuffer;
    private int vbo;
    private int vao;
    private boolean ready;

    int getOesTextureId() {
        return oesTextureId;
    }

    boolean isReady() {
        return ready;
    }

    /** Creates the OES texture, FBO, shader program and geometry. GL thread only. */
    void init() {
        int[] ids = new int[1];
        GLES30.glGenTextures(1, ids, 0);
        oesTextureId = ids[0];
        GLES30.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, oesTextureId);
        GLES30.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES30.GL_TEXTURE_MIN_FILTER, GLES30.GL_LINEAR);
        GLES30.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES30.GL_TEXTURE_MAG_FILTER, GLES30.GL_LINEAR);
        GLES30.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES30.GL_TEXTURE_WRAP_S, GLES30.GL_CLAMP_TO_EDGE);
        GLES30.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES30.GL_TEXTURE_WRAP_T, GLES30.GL_CLAMP_TO_EDGE);
        GLES30.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, 0);

        program = buildProgram(VERTEX_SHADER, FRAGMENT_SHADER);
        positionLoc = GLES30.glGetAttribLocation(program, "a_Position");
        texCoordLoc = GLES30.glGetAttribLocation(program, "a_TexCoord");
        samplerLoc = GLES30.glGetUniformLocation(program, "s_Texture");

        GLES30.glGenFramebuffers(1, ids, 0);
        framebuffer = ids[0];

        FloatBuffer quad = ByteBuffer.allocateDirect(QUAD.length * 4)
                .order(ByteOrder.nativeOrder())
                .asFloatBuffer();
        quad.put(QUAD).position(0);

        int[] prevVao = new int[1];
        int[] prevVbo = new int[1];
        GLES30.glGetIntegerv(GLES30.GL_VERTEX_ARRAY_BINDING, prevVao, 0);
        GLES30.glGetIntegerv(GLES30.GL_ARRAY_BUFFER_BINDING, prevVbo, 0);

        GLES30.glGenVertexArrays(1, ids, 0);
        vao = ids[0];
        GLES30.glGenBuffers(1, ids, 0);
        vbo = ids[0];
        GLES30.glBindVertexArray(vao);
        GLES30.glBindBuffer(GLES30.GL_ARRAY_BUFFER, vbo);
        GLES30.glBufferData(GLES30.GL_ARRAY_BUFFER, QUAD.length * 4, quad, GLES30.GL_STATIC_DRAW);
        GLES30.glEnableVertexAttribArray(positionLoc);
        GLES30.glVertexAttribPointer(positionLoc, 2, GLES30.GL_FLOAT, false, 16, 0);
        GLES30.glEnableVertexAttribArray(texCoordLoc);
        GLES30.glVertexAttribPointer(texCoordLoc, 2, GLES30.GL_FLOAT, false, 16, 8);

        GLES30.glBindVertexArray(prevVao[0]);
        GLES30.glBindBuffer(GLES30.GL_ARRAY_BUFFER, prevVbo[0]);
        ready = program != 0;
        Log.i(TAG, "init oesTexture=" + oesTextureId + " program=" + program + " fbo=" + framebuffer);
    }

    /** Draws the latched OES image into Unity's 2D texture. GL thread only. */
    void blit(int unityTextureId, int width, int height) {
        if (!ready || unityTextureId == 0 || width <= 0 || height <= 0) {
            return;
        }
        int[] prevFbo = new int[1];
        int[] prevViewport = new int[4];
        int[] prevProgram = new int[1];
        int[] prevVao = new int[1];
        int[] prevActiveTex = new int[1];
        GLES30.glGetIntegerv(GLES30.GL_FRAMEBUFFER_BINDING, prevFbo, 0);
        GLES30.glGetIntegerv(GLES30.GL_VIEWPORT, prevViewport, 0);
        GLES30.glGetIntegerv(GLES30.GL_CURRENT_PROGRAM, prevProgram, 0);
        GLES30.glGetIntegerv(GLES30.GL_VERTEX_ARRAY_BINDING, prevVao, 0);
        GLES30.glGetIntegerv(GLES30.GL_ACTIVE_TEXTURE, prevActiveTex, 0);
        boolean blend = GLES30.glIsEnabled(GLES30.GL_BLEND);
        boolean depth = GLES30.glIsEnabled(GLES30.GL_DEPTH_TEST);
        boolean scissor = GLES30.glIsEnabled(GLES30.GL_SCISSOR_TEST);
        boolean cull = GLES30.glIsEnabled(GLES30.GL_CULL_FACE);

        GLES30.glBindFramebuffer(GLES30.GL_FRAMEBUFFER, framebuffer);
        GLES30.glFramebufferTexture2D(
                GLES30.GL_FRAMEBUFFER, GLES30.GL_COLOR_ATTACHMENT0, GLES30.GL_TEXTURE_2D, unityTextureId, 0);
        int status = GLES30.glCheckFramebufferStatus(GLES30.GL_FRAMEBUFFER);
        if (status != GLES30.GL_FRAMEBUFFER_COMPLETE) {
            Log.e(TAG, "Framebuffer incomplete: 0x" + Integer.toHexString(status));
        } else {
            GLES30.glViewport(0, 0, width, height);
            GLES30.glDisable(GLES30.GL_BLEND);
            GLES30.glDisable(GLES30.GL_DEPTH_TEST);
            GLES30.glDisable(GLES30.GL_SCISSOR_TEST);
            GLES30.glDisable(GLES30.GL_CULL_FACE);
            GLES30.glColorMask(true, true, true, true);
            GLES30.glUseProgram(program);
            GLES30.glBindVertexArray(vao);
            GLES30.glActiveTexture(GLES30.GL_TEXTURE0);
            GLES30.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, oesTextureId);
            GLES30.glUniform1i(samplerLoc, 0);
            GLES30.glDrawArrays(GLES30.GL_TRIANGLE_STRIP, 0, 4);
            GLES30.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, 0);
        }
        GLES30.glFramebufferTexture2D(
                GLES30.GL_FRAMEBUFFER, GLES30.GL_COLOR_ATTACHMENT0, GLES30.GL_TEXTURE_2D, 0, 0);

        // Restore the GL state Unity may rely on (C# additionally calls GL.InvalidateState()).
        GLES30.glBindFramebuffer(GLES30.GL_FRAMEBUFFER, prevFbo[0]);
        GLES30.glViewport(prevViewport[0], prevViewport[1], prevViewport[2], prevViewport[3]);
        GLES30.glUseProgram(prevProgram[0]);
        GLES30.glBindVertexArray(prevVao[0]);
        GLES30.glActiveTexture(prevActiveTex[0]);
        setEnabled(GLES30.GL_BLEND, blend);
        setEnabled(GLES30.GL_DEPTH_TEST, depth);
        setEnabled(GLES30.GL_SCISSOR_TEST, scissor);
        setEnabled(GLES30.GL_CULL_FACE, cull);
    }

    /** Releases GL objects. GL thread only. */
    void release() {
        int[] ids = new int[1];
        if (framebuffer != 0) {
            ids[0] = framebuffer;
            GLES30.glDeleteFramebuffers(1, ids, 0);
            framebuffer = 0;
        }
        if (vbo != 0) {
            ids[0] = vbo;
            GLES30.glDeleteBuffers(1, ids, 0);
            vbo = 0;
        }
        if (vao != 0) {
            ids[0] = vao;
            GLES30.glDeleteVertexArrays(1, ids, 0);
            vao = 0;
        }
        if (program != 0) {
            GLES30.glDeleteProgram(program);
            program = 0;
        }
        if (oesTextureId != 0) {
            ids[0] = oesTextureId;
            GLES30.glDeleteTextures(1, ids, 0);
            oesTextureId = 0;
        }
        ready = false;
    }

    private static void setEnabled(int cap, boolean enabled) {
        if (enabled) {
            GLES30.glEnable(cap);
        } else {
            GLES30.glDisable(cap);
        }
    }

    private static int buildProgram(String vertexSource, String fragmentSource) {
        int vs = compileShader(GLES30.GL_VERTEX_SHADER, vertexSource);
        int fs = compileShader(GLES30.GL_FRAGMENT_SHADER, fragmentSource);
        if (vs == 0 || fs == 0) {
            return 0;
        }
        int prog = GLES30.glCreateProgram();
        GLES30.glAttachShader(prog, vs);
        GLES30.glAttachShader(prog, fs);
        GLES30.glLinkProgram(prog);
        int[] status = new int[1];
        GLES30.glGetProgramiv(prog, GLES30.GL_LINK_STATUS, status, 0);
        GLES30.glDeleteShader(vs);
        GLES30.glDeleteShader(fs);
        if (status[0] == 0) {
            Log.e(TAG, "linkProgram failed: " + GLES30.glGetProgramInfoLog(prog));
            GLES30.glDeleteProgram(prog);
            return 0;
        }
        return prog;
    }

    private static int compileShader(int type, String source) {
        int shader = GLES30.glCreateShader(type);
        GLES30.glShaderSource(shader, source);
        GLES30.glCompileShader(shader);
        int[] status = new int[1];
        GLES30.glGetShaderiv(shader, GLES30.GL_COMPILE_STATUS, status, 0);
        if (status[0] == 0) {
            Log.e(TAG, "compileShader failed: " + GLES30.glGetShaderInfoLog(shader));
            GLES30.glDeleteShader(shader);
            return 0;
        }
        return shader;
    }
}
