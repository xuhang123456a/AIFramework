#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

public enum RenderSortTypeNew
{
    Canvas = 1,
    Spine,
    Renderer,
}

public class RenderSortComponentNew : MonoBehaviour
{
    /// <summary>参考目标渲染方式。</summary>
    public RenderSortTypeNew targetRenderType = RenderSortTypeNew.Canvas;
    public RenderSortTypeNew seltRenderType = RenderSortTypeNew.Renderer;

    public GameObject? target;

    private Renderer? _targetRenderer;
    private Canvas? _targetCanvas;
    public bool updateTarget;

    public int offset;

    private SortingGroup? _sortingGroup;
    private Canvas? _canvas;

    public void SetCanvasOffset(GameObject target, int offset)
    {
        this.target = target;
        this.offset = offset;
        targetRenderType = RenderSortTypeNew.Canvas;
        seltRenderType = RenderSortTypeNew.Canvas;
        UpdateTarget();
    }

    private void UpdateTarget()
    {
        if (target != null)
        {
            if (targetRenderType == RenderSortTypeNew.Spine || targetRenderType == RenderSortTypeNew.Renderer)
            {
                _targetRenderer = target.GetComponent<Renderer>();
                _targetCanvas = null;
            }
            else
            {
                _targetCanvas = target.GetComponentInParent<Canvas>();
                _targetRenderer = null;
            }
        }
        else
        {
            _targetRenderer = null;
            _targetCanvas = null;
        }

        if (seltRenderType == RenderSortTypeNew.Canvas)
        {
            _canvas = gameObject.GetComponent<Canvas>();
        }
        else
        {
            _sortingGroup = gameObject.GetComponent<SortingGroup>();
        }
    }

    private void Awake()
    {
        UpdateTarget();
        Update();
    }

    private void Update()
    {
        if (updateTarget)
        {
            UpdateTarget();
        }

        if (_sortingGroup != null)
        {
            if (_targetCanvas != null && _sortingGroup.sortingOrder != _targetCanvas.sortingOrder + offset)
            {
                _sortingGroup.sortingOrder = _targetCanvas.sortingOrder + offset;
            }

            if (_targetRenderer != null && _sortingGroup.sortingOrder != _targetRenderer.sortingOrder + offset)
            {
                _sortingGroup.sortingOrder = _targetRenderer.sortingOrder + offset;
            }
        }

        if (_canvas != null)
        {
            if (_targetCanvas != null && _canvas.sortingOrder != _targetCanvas.sortingOrder + offset)
            {
                _canvas.sortingOrder = _targetCanvas.sortingOrder + offset;
            }

            if (_targetRenderer != null && _canvas.sortingOrder != _targetRenderer.sortingOrder + offset)
            {
                _canvas.sortingOrder = _targetRenderer.sortingOrder + offset;
            }
        }
    }
}
