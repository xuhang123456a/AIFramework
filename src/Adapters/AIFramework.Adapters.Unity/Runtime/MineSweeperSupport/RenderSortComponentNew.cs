using System;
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
    /// <summary>
    /// 参考目标渲染方式
    /// </summary>
    public RenderSortTypeNew targetRenderType = RenderSortTypeNew.Canvas;
    public RenderSortTypeNew seltRenderType = RenderSortTypeNew.Renderer;

    public GameObject target;

    private Renderer targetRenderer;
    private Canvas targetCanvas;
    public bool updateTarget;

    public int offset;

    private SortingGroup m_sortingGroup;
    private Canvas m_canvas;
    //        private Renderer own;

    public void SetCanvasOffset(GameObject target, int offset)
    {
        this.target = target;
        this.offset = offset;
        targetRenderType = RenderSortTypeNew.Canvas;
        seltRenderType = RenderSortTypeNew.Canvas;
        UpdateTarger();
    }

    void UpdateTarger()
    {
        if (target)
        {
            if (targetRenderType == RenderSortTypeNew.Spine || targetRenderType == RenderSortTypeNew.Renderer)
            {
                targetRenderer = target.GetComponent<Renderer>();
            }
            else
            {
                targetCanvas = target.GetComponentInParent<Canvas>();
            }
        }
        if (seltRenderType == RenderSortTypeNew.Canvas)
        {
            m_canvas = this.gameObject.GetComponent<Canvas>();
        }
        else
        {
            m_sortingGroup = this.gameObject.GetComponent<SortingGroup>();
        }
    }

    void Awake()
    {
        UpdateTarger();
        Update();
    }


    void Update()
    {
        if(updateTarget)UpdateTarger();
        if (m_sortingGroup)
        {
            if (targetCanvas != null && m_sortingGroup.sortingOrder != targetCanvas.sortingOrder + offset)
            {
                m_sortingGroup.sortingOrder = targetCanvas.sortingOrder + offset;
            }

            if (targetRenderer != null && m_sortingGroup.sortingOrder != targetRenderer.sortingOrder + offset)
            {
                m_sortingGroup.sortingOrder = targetRenderer.sortingOrder + offset;
            }
        }
        if (m_canvas)
        {
            if (targetCanvas != null && m_canvas.sortingOrder != targetCanvas.sortingOrder + offset)
            {
                m_canvas.sortingOrder = targetCanvas.sortingOrder + offset;
            }
            if (targetRenderer != null && m_canvas.sortingOrder != targetRenderer.sortingOrder + offset)
            {
                m_canvas.sortingOrder = targetRenderer.sortingOrder + offset;
            }
        }

    }
}