#nullable enable
using UnityEngine;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷玩法专用音效播放器：持有全部 29 份原版音效剪辑并通过场景生成脚本直接绑定。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperAudioPlayer : MonoBehaviour
    {
        [SerializeField] private AudioClip bgmClip = null!;
        [SerializeField] private AudioClip clickPickClip = null!;
        [SerializeField] private AudioClip clickCheckClip = null!;
        [SerializeField] private AudioClip clickChangeClip = null!;
        [SerializeField] private AudioClip signFlagClip = null!;
        [SerializeField] private AudioClip mineHitClip = null!;

        [SerializeField] private AudioClip openScore1Clip = null!;
        [SerializeField] private AudioClip openScore2Clip = null!;
        [SerializeField] private AudioClip openScore3Clip = null!;
        [SerializeField] private AudioClip openScore4Clip = null!;

        [SerializeField] private AudioClip propClickClip = null!;
        [SerializeField] private AudioClip propGetClip = null!;
        [SerializeField] private AudioClip propScanClip = null!;
        [SerializeField] private AudioClip propDetectClip = null!;

        [SerializeField] private AudioClip voiceGoodClip = null!;
        [SerializeField] private AudioClip voiceGreatClip = null!;
        [SerializeField] private AudioClip voiceAwesomeClip = null!;
        [SerializeField] private AudioClip voiceExcellentClip = null!;

        [SerializeField] private AudioClip timeHintClip = null!;
        [SerializeField] private AudioClip countdownTickClip = null!;
        [SerializeField] private AudioClip countdownSecondClip = null!;
        [SerializeField] private AudioClip timeOutClip = null!;
        [SerializeField] private AudioClip allClearClip = null!;

        [SerializeField] private AudioClip winScore1Clip = null!;
        [SerializeField] private AudioClip winScore2Clip = null!;
        [SerializeField] private AudioClip winScore3Clip = null!;
        [SerializeField] private AudioClip winScore4Clip = null!;
        [SerializeField] private AudioClip winScrollClip = null!;
        [SerializeField] private AudioClip winScrollEndClip = null!;

        private AudioSource? _bgmSource;
        private AudioSource? _sfxSource;
        private bool _isMuted;

        /// <summary>当前是否处于静音状态。</summary>
        public bool IsMuted
        {
            get { return _isMuted; }
        }

        private void Awake()
        {
            EnsureSources();
        }

        /// <summary>开始循环播放扫雷 BGM。</summary>
        public void PlayBgm()
        {
            EnsureSources();
            if (_bgmSource == null || bgmClip == null)
            {
                return;
            }

            _bgmSource.clip = bgmClip;
            _bgmSource.loop = true;
            _bgmSource.volume = 0.45f;
            _bgmSource.mute = _isMuted;
            if (!_bgmSource.isPlaying)
            {
                _bgmSource.Play();
            }
        }

        /// <summary>停止 BGM。</summary>
        public void StopBgm()
        {
            if (_bgmSource != null)
            {
                _bgmSource.Stop();
            }
        }

        /// <summary>切换静音并返回切换后的静音状态。</summary>
        public bool ToggleMute()
        {
            _isMuted = !_isMuted;
            if (_bgmSource != null)
            {
                _bgmSource.mute = _isMuted;
            }

            if (_sfxSource != null)
            {
                _sfxSource.mute = _isMuted;
            }

            return _isMuted;
        }

        /// <summary>按单次翻开格数播放对应挖格/连开音效。</summary>
        public void PlayOpenScore(int newlyRevealed)
        {
            if (newlyRevealed < 5)
            {
                PlayOneShot(clickPickClip);
            }
            else if (newlyRevealed < 10)
            {
                PlayOneShot(openScore1Clip);
            }
            else if (newlyRevealed < 15)
            {
                PlayOneShot(openScore2Clip);
            }
            else if (newlyRevealed < 20)
            {
                PlayOneShot(openScore3Clip);
            }
            else
            {
                PlayOneShot(openScore4Clip);
            }
        }

        public void PlayFlag() { PlayOneShot(signFlagClip); }
        public void PlayClickCheck() { PlayOneShot(clickCheckClip); }
        public void PlayModeChange() { PlayOneShot(clickChangeClip); }
        public void PlayMineHit() { PlayOneShot(mineHitClip); }
        public void PlayPropClick() { PlayOneShot(propClickClip); }
        public void PlayPropGet() { PlayOneShot(propGetClip); }
        public void PlayPropScan() { PlayOneShot(propScanClip); }
        public void PlayPropDetect() { PlayOneShot(propDetectClip); }
        public void PlayTimeHint() { PlayOneShot(timeHintClip); }
        public void PlayCountdownTick() { PlayOneShot(countdownTickClip != null ? countdownTickClip : countdownSecondClip); }
        public void PlayCountdownSecond() { PlayOneShot(countdownSecondClip); }
        public void PlayTimeOut() { PlayOneShot(timeOutClip); }
        public void PlayAllClear() { PlayOneShot(allClearClip); }
        public void PlayWinScroll() { PlayOneShot(winScrollClip); }
        public void PlayWinScrollEnd() { PlayOneShot(winScrollEndClip); }

        /// <summary>播放评级语音（0=Good, 1=Great, 2=Awesome, 3=Excellent）。</summary>
        public void PlayRatingVoice(int index)
        {
            switch (index)
            {
                case 0:
                    PlayOneShot(voiceGoodClip);
                    break;
                case 1:
                    PlayOneShot(voiceGreatClip);
                    break;
                case 2:
                    PlayOneShot(voiceAwesomeClip);
                    break;
                default:
                    PlayOneShot(voiceExcellentClip);
                    break;
            }
        }

        /// <summary>播放结算逐项加分音效（stepIndex = 1..4）。</summary>
        public void PlayWinScore(int stepIndex)
        {
            switch (stepIndex)
            {
                case 1:
                    PlayOneShot(winScore1Clip);
                    break;
                case 2:
                    PlayOneShot(winScore2Clip);
                    break;
                case 3:
                    PlayOneShot(winScore3Clip);
                    break;
                default:
                    PlayOneShot(winScore4Clip);
                    break;
            }
        }

        private void EnsureSources()
        {
            if (_bgmSource == null)
            {
                _bgmSource = gameObject.AddComponent<AudioSource>();
                _bgmSource.playOnAwake = false;
                _bgmSource.loop = true;
                _bgmSource.spatialBlend = 0f;
            }

            if (_sfxSource == null)
            {
                _sfxSource = gameObject.AddComponent<AudioSource>();
                _sfxSource.playOnAwake = false;
                _sfxSource.loop = false;
                _sfxSource.spatialBlend = 0f;
            }
        }

        private void PlayOneShot(AudioClip? clip)
        {
            if (_isMuted || clip == null)
            {
                return;
            }

            EnsureSources();
            if (_sfxSource != null)
            {
                _sfxSource.PlayOneShot(clip);
            }
        }
    }
}
