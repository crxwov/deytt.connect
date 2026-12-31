#include <jni.h>
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include "bridge.h"

extern int64_t l3apStart(char* profileJson, char* username, char* password, int64_t protectorHandle);
extern char* l3apLastError(void);
extern int l3apPort(int64_t handle);
extern int l3apConnected(int64_t handle);
extern int64_t l3apBytesSent(int64_t handle);
extern int64_t l3apBytesReceived(int64_t handle);
extern char* l3apStatsJSON(int64_t handle);
extern void l3apTriggerReprobe(int64_t handle);
extern void l3apStop(int64_t handle);

typedef struct ProtectorRef {
    int64_t id;
    int64_t inst_handle;
    JavaVM* vm;
    jobject protector;
    jmethodID protectMethod;
    int refcount;
    int closing;
    struct ProtectorRef* next;
} ProtectorRef;

static pthread_mutex_t g_mu = PTHREAD_MUTEX_INITIALIZER;
static ProtectorRef* g_refs = NULL;
static int64_t g_next_id = 1;

static ProtectorRef* acquire_ref(int64_t id) {
    pthread_mutex_lock(&g_mu);
    for (ProtectorRef* r = g_refs; r != NULL; r = r->next) {
        if (r->id == id && !r->closing) {
            r->refcount++;
            pthread_mutex_unlock(&g_mu);
            return r;
        }
    }
    pthread_mutex_unlock(&g_mu);
    return NULL;
}

static void release_ref(JNIEnv* env, ProtectorRef* ref, int detach) {
    JavaVM* vm = ref->vm;
    int should_free = 0;
    pthread_mutex_lock(&g_mu);
    ref->refcount--;
    if (ref->closing && ref->refcount == 0) {
        ProtectorRef** cur = &g_refs;
        while (*cur != NULL) {
            if (*cur == ref) {
                *cur = ref->next;
                should_free = 1;
                break;
            }
            cur = &(*cur)->next;
        }
    }
    pthread_mutex_unlock(&g_mu);
    if (should_free && env != NULL) {
        (*env)->DeleteGlobalRef(env, ref->protector);
        free(ref);
    }
    if (detach && env != NULL && vm != NULL) {
        (*vm)->DetachCurrentThread(vm);
    }
}

static void mark_closing_and_release(JNIEnv* env, int64_t id) {
    ProtectorRef* target = NULL;
    int should_free = 0;
    pthread_mutex_lock(&g_mu);
    ProtectorRef** cur = &g_refs;
    while (*cur != NULL) {
        if ((*cur)->id == id || ((*cur)->inst_handle != 0 && (*cur)->inst_handle == id)) {
            target = *cur;
            target->closing = 1;
            if (target->refcount == 0) {
                *cur = target->next;
                should_free = 1;
            }
            break;
        }
        cur = &(*cur)->next;
    }
    pthread_mutex_unlock(&g_mu);
    if (should_free && target != NULL && env != NULL) {
        (*env)->DeleteGlobalRef(env, target->protector);
        free(target);
    }
}

int l3ap_protect_fd(int64_t handle, int fd) {
    if (handle == 0) return 0;
    ProtectorRef* ref = acquire_ref(handle);
    if (ref == NULL) return 0;

    JNIEnv* env = NULL;
    int detach = 0;
    jint status = (*ref->vm)->GetEnv(ref->vm, (void**)&env, JNI_VERSION_1_6);
    if (status == JNI_EDETACHED) {
        if ((*ref->vm)->AttachCurrentThread(ref->vm, &env, NULL) != JNI_OK || env == NULL) {
            release_ref(NULL, ref, 0);
            return 0;
        }
        detach = 1;
    } else if (status != JNI_OK || env == NULL) {
        release_ref(NULL, ref, 0);
        return 0;
    }

    jboolean ok = (*env)->CallBooleanMethod(env, ref->protector, ref->protectMethod, (jint)fd);
    if ((*env)->ExceptionCheck(env)) {
        (*env)->ExceptionClear(env);
        ok = JNI_FALSE;
    }
    release_ref(env, ref, detach);
    return ok ? 1 : 0;
}

static void bind_ref_to_handle(int64_t ref_id, int64_t inst_handle) {
    pthread_mutex_lock(&g_mu);
    for (ProtectorRef* r = g_refs; r != NULL; r = r->next) {
        if (r->id == ref_id) {
            r->inst_handle = inst_handle;
            break;
        }
    }
    pthread_mutex_unlock(&g_mu);
}

JNIEXPORT jlong JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeStart(
    JNIEnv* env, jclass clazz, jstring profile, jstring username, jstring password, jobject protector) {
    (void)clazz;
    if (profile == NULL || username == NULL || password == NULL || protector == NULL) {
        return 0;
    }
    const char* cProf = (*env)->GetStringUTFChars(env, profile, NULL);
    const char* cUser = (*env)->GetStringUTFChars(env, username, NULL);
    const char* cPass = (*env)->GetStringUTFChars(env, password, NULL);
    if (cProf == NULL || cUser == NULL || cPass == NULL) {
        if (cProf) (*env)->ReleaseStringUTFChars(env, profile, cProf);
        if (cUser) (*env)->ReleaseStringUTFChars(env, username, cUser);
        if (cPass) (*env)->ReleaseStringUTFChars(env, password, cPass);
        return 0;
    }

    ProtectorRef* ref = (ProtectorRef*)calloc(1, sizeof(ProtectorRef));
    if (ref == NULL) {
        (*env)->ReleaseStringUTFChars(env, profile, cProf);
        (*env)->ReleaseStringUTFChars(env, username, cUser);
        (*env)->ReleaseStringUTFChars(env, password, cPass);
        return 0;
    }
    if ((*env)->GetJavaVM(env, &ref->vm) != JNI_OK) {
        free(ref);
        (*env)->ReleaseStringUTFChars(env, profile, cProf);
        (*env)->ReleaseStringUTFChars(env, username, cUser);
        (*env)->ReleaseStringUTFChars(env, password, cPass);
        return 0;
    }
    jobject gref = (*env)->NewGlobalRef(env, protector);
    jclass pcls = (*env)->GetObjectClass(env, protector);
    jmethodID mid = pcls ? (*env)->GetMethodID(env, pcls, "protect", "(I)Z") : NULL;
    if (pcls) (*env)->DeleteLocalRef(env, pcls);
    if ((*env)->ExceptionCheck(env)) (*env)->ExceptionClear(env);
    if (gref == NULL || mid == NULL) {
        if (gref) (*env)->DeleteGlobalRef(env, gref);
        free(ref);
        (*env)->ReleaseStringUTFChars(env, profile, cProf);
        (*env)->ReleaseStringUTFChars(env, username, cUser);
        (*env)->ReleaseStringUTFChars(env, password, cPass);
        return 0;
    }

    pthread_mutex_lock(&g_mu);
    int64_t tmp_id = -(g_next_id++);
    ref->id = tmp_id;
    ref->protector = gref;
    ref->protectMethod = mid;
    ref->next = g_refs;
    g_refs = ref;
    pthread_mutex_unlock(&g_mu);

    int64_t handle = l3apStart((char*)cProf, (char*)cUser, (char*)cPass, tmp_id);
    (*env)->ReleaseStringUTFChars(env, profile, cProf);
    (*env)->ReleaseStringUTFChars(env, username, cUser);
    (*env)->ReleaseStringUTFChars(env, password, cPass);

    if (handle == 0) {
        mark_closing_and_release(env, tmp_id);
    } else {
        bind_ref_to_handle(tmp_id, handle);
    }
    return (jlong)handle;
}

JNIEXPORT jstring JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeError(JNIEnv* env, jclass clazz) {
    (void)clazz;
    char* msg = l3apLastError();
    if (!msg) return (*env)->NewStringUTF(env, "unknown l3ap error");
    jstring res = (*env)->NewStringUTF(env, msg);
    free(msg);
    return res;
}

JNIEXPORT jint JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativePort(JNIEnv* env, jclass clazz, jlong handle) {
    (void)env; (void)clazz;
    return (jint)l3apPort((int64_t)handle);
}

JNIEXPORT jboolean JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeConnected(JNIEnv* env, jclass clazz, jlong handle) {
    (void)env; (void)clazz;
    return l3apConnected((int64_t)handle) ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jlong JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeBytesSent(JNIEnv* env, jclass clazz, jlong handle) {
    (void)env; (void)clazz;
    return (jlong)l3apBytesSent((int64_t)handle);
}

JNIEXPORT jlong JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeBytesReceived(JNIEnv* env, jclass clazz, jlong handle) {
    (void)env; (void)clazz;
    return (jlong)l3apBytesReceived((int64_t)handle);
}

JNIEXPORT jstring JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeStatsJson(JNIEnv* env, jclass clazz, jlong handle) {
    (void)clazz;
    char* msg = l3apStatsJSON((int64_t)handle);
    if (!msg) return (*env)->NewStringUTF(env, "{}");
    jstring res = (*env)->NewStringUTF(env, msg);
    free(msg);
    return res;
}

JNIEXPORT void JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeTriggerReprobe(JNIEnv* env, jclass clazz, jlong handle) {
    (void)env; (void)clazz;
    l3apTriggerReprobe((int64_t)handle);
}

JNIEXPORT void JNICALL Java_space_deytt_l3ap_L3apProxyBackend_nativeStop(JNIEnv* env, jclass clazz, jlong handle) {
    (void)clazz;
    if (handle == 0) return;
    l3apStop((int64_t)handle);
    mark_closing_and_release(env, (int64_t)handle);
}
